// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A session that acts as a phone or a tablet: the one setting that names it, what a page reads
/// of it, and the session's tabs, which come back at a resume.
/// </summary>
/// <remarks>
/// <para>
/// <b>The maintainer's 241 a, 2026-12-28, in his words verbatim:</b> <i>"241 *"</i>, for the
/// choice that read: <i>"Sessions that act as a phone or tablet: screen size, touch, sharpness.
/// One setting with the device's name. Playwright drops the first tab when a session is resumed,
/// which has to be worked around. An iPhone is still not Safari."</i>
/// </para>
/// <para>
/// <b>A session with a window is measured and not run here</b>, because it would put a page on
/// the person's screen
/// ([kb](../../internals/kb/playwright/provisioning-and-timings.md#a-chromium-session-that-acts-as-a-phone-loses-a-tab-at-every-restart-and-how-it-keeps-them----measured-2026-12-28)).
/// </para>
/// </remarks>
internal sealed partial class DeviceTests
{
    private const string Phone = "Pixel 7";

    /// <summary>
    /// What a tab says to the site when it opens: its own name, what it reads of the device, how
    /// long its history is and whether what it kept for itself is still there.
    /// </summary>
    private const string Tab =
        """
        <!doctype html><meta name="viewport" content="width=device-width, initial-scale=1"><title>tab</title><script>
        const kept = sessionStorage.getItem('kept') === 'yes';
        sessionStorage.setItem('kept', 'yes');
        fetch('/read', { headers: { 'x-tab': JSON.stringify({
          name: location.pathname.slice(1),
          page: `${innerWidth}x${innerHeight}`,
          sharpness: String(devicePixelRatio),
          finger: String(matchMedia('(pointer: coarse)').matches && 'ontouchstart' in window),
          agent: navigator.userAgent,
          history: String(history.length),
          kept: String(kept),
        }) } });
        </script>
        """;

    /// <summary>
    /// The binary knows exactly the devices the snapshot carries, and the names the parameter
    /// gives as examples are among them, upright and on their side.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheBinaryKnowsTheDevicesOfThePayloadsPlaywright()
    {
        var snapshot = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "upstream-snapshots", "tools-list.json")))!["devices"]!.AsObject();

        await Assert.That(DeviceCatalogue.All.Values.Select(device => $"{device.Name}|{device.IsMobile}|{device.UserAgent}"))
            .IsEquivalentTo(snapshot.Select(device => $"{device.Key}|{(bool)device.Value!["isMobile"]!}|{(string)device.Value!["userAgent"]!}"));

        await using var rig = await McpTestHarness.ThroughTheProxyAsync();

        var listed = await rig.Client.RoundTripAsync("tools/list");

        foreach (var tool in listed["tools"]!.AsArray().Where(tool => (string?)tool!["name"] is SessionToolSurface.Init or SessionToolSurface.Resume))
        {
            var description = (string)tool!["inputSchema"]!["properties"]![RunSettingNames.Device]!["description"]!;
            var named = Quoted().Matches(description).Select(match => match.Groups[1].Value).Where(name => name is not (" landscape" or RunSettingNames.Viewport)).ToList();

            await Assert.That(named.Count).IsGreaterThan(2);

            foreach (var name in named)
            {
                await Assert.That(DeviceCatalogue.Find(name)).IsNotNull().Because($"{tool["name"]} gives '{name}' as an example");
                await Assert.That(DeviceCatalogue.Find(name + " landscape")).IsNotNull().Because($"{tool["name"]} says '{name}' has a second one on its side");
            }
        }
    }

    /// <summary>
    /// The names near one that is none are the ones a person meant: spelled together, in small
    /// letters, or half remembered.
    /// </summary>
    /// <param name="asked">The name asked for.</param>
    /// <param name="first">The nearest one.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments("pixel7", "Pixel 7")]
    [Arguments("PIXEL 7", "Pixel 7")]
    [Arguments("Google Pixel 7", "Pixel 7")]
    [Arguments("iphone15pro", "iPhone 15 Pro")]
    [Arguments("ipad mini", "iPad Mini")]
    [Arguments("Galaxy S 24", "Galaxy S24")]
    [Arguments("pixel 7 landscape", "Pixel 7 landscape")]
    public async Task TheNamesNearAWrongOneBeginWithTheOneThatWasMeant(string asked, string first)
    {
        var near = DeviceCatalogue.Near(asked);

        await Assert.That(near[0]).IsEqualTo(first);
        await Assert.That(near.Count).IsEqualTo(5);
        await Assert.That(near.Any(name => name.EndsWith(" landscape", StringComparison.Ordinal))).IsEqualTo(asked.EndsWith("landscape", StringComparison.Ordinal));
    }

    /// <summary>
    /// What a browser is started with for a device: its name on the browser server's command line
    /// and no size in the file, the device's own user agent from Chromium's first request on, and
    /// a first page that is no tab where Playwright closes the first page.
    /// </summary>
    /// <param name="browser">The family.</param>
    /// <param name="device">The device, or nothing for none.</param>
    /// <param name="headed">Whether the launch has a window.</param>
    /// <param name="startsOnAnAppPage">Whether the first page is an app window's.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments(ProvisionedBrowsers.Chromium, null, false, false)]
    [Arguments(ProvisionedBrowsers.Chromium, Phone, false, true)]
    [Arguments(ProvisionedBrowsers.Chromium, Phone, true, true)]
    [Arguments(ProvisionedBrowsers.Chromium, "Desktop Chrome HiDPI", false, false)]
    [Arguments(ProvisionedBrowsers.Firefox, Phone, false, false)]
    [Arguments(ProvisionedBrowsers.Firefox, null, true, false)]
    public async Task ADeviceGoesToTheBrowserServerByItsNameAndTheFileSaysNoSize(string browser, string? device, bool headed, bool startsOnAnAppPage)
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var scratch = await ScratchDirectory.CreateAsync("device-config");

        var config = BrowserConfiguration.ForSession(
            SessionPath.For(scratch.Path),
            headed,
            browser,
            transcript: false,
            RunOptions.Default with { Device = device },
            hiddenUserAgent: "a hidden Chromium's own",
            look: new WindowsLook(new ViewportSize(3840, 2160), Dark: true));

        var options = await ChildLaunch.CreateAsync(RepositoryPayload.Layout, scratch.Path, scratch.Path, Path.Combine(scratch.Path, "config.json"), config);
        var arguments = options.Arguments.ToList();
        var flag = arguments.IndexOf(ChildLaunch.DeviceFlag);

        await Assert.That(flag < 0 ? null : arguments[flag + 1]).IsEqualTo(device);

        var file = JsonNode.Parse(config.Json)!["browser"]!;

        await Assert.That(file["contextOptions"]!["viewport"] is null).IsEqualTo(device is not null);
        await Assert.That(file["contextOptions"]!["screen"] is null).IsEqualTo(device is not null || headed);
        await Assert.That((string?)file["contextOptions"]!["colorScheme"]).IsEqualTo("dark");

        var switches = (file["launchOptions"]!["args"]?.AsArray() ?? []).Select(node => (string)node!).ToList();
        var agents = switches.Where(argument => argument.StartsWith(HeadedUserAgent.Switch, StringComparison.Ordinal)).Select(argument => argument[HeadedUserAgent.Switch.Length..]).ToList();

        await Assert.That(switches.Contains(DeviceTabs.FirstPageArgument)).IsEqualTo(startsOnAnAppPage);
        await Assert.That(agents.SingleOrDefault()).IsEqualTo(
            browser is ProvisionedBrowsers.Firefox ? null
            : device is not null ? DeviceCatalogue.Find(device)!.UserAgent
            : "a hidden Chromium's own");
    }

    /// <summary>
    /// A name the browser server does not have, and a device beside a viewport, are refused with
    /// what to do instead, by both tools, and nothing is made.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AWrongNameAndADeviceBesideAViewportAreRefused()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "device-refused");

        foreach (var (tool, own) in new (string, JsonObject)[]
        {
            (SessionToolSurface.Init, new JsonObject { ["purpose"] = "a session the suite is refused" }),
            (SessionToolSurface.Resume, new JsonObject { [SessionToolSurface.WhyParameter] = "the suite is refused" }),
        })
        {
            var wrong = await CallAsync(rig, tool, Settings(directory, "pixel7", own));

            await Assert.That((bool?)wrong["isError"] is true).IsTrue();
            await Assert.That(TextOf(wrong)).StartsWith("'device' = 'pixel7' is not a device Playwright knows by that name. Near it are 'Pixel 7', ");
            await Assert.That(TextOf(wrong)).EndsWith("Nothing was created and nothing was changed.");

            var both = Settings(directory, Phone, own);

            both[RunSettingNames.Viewport] = "1280x720";

            var refused = await CallAsync(rig, tool, both);

            await Assert.That((bool?)refused["isError"] is true).IsTrue();
            await Assert.That(TextOf(refused)).IsEqualTo(SessionErrors.DeviceAndViewport());
        }

        await Assert.That(Directory.Exists(directory)).IsFalse();
    }

    /// <summary>
    /// The device a run acted as is in the record, a resume that leaves it out or names another
    /// says so once, and its size is no second difference.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheDeviceIsRecordedAndComparedLikeEverySetting()
    {
        var desktop = new SessionRunSettings(false, false, false, RunOptions.Default with { Viewport = new ViewportSize(1280, 720) }, IdleSetting.Of(10));
        var phone = desktop with { Run = RunOptions.Default with { Device = Phone } };
        var tablet = desktop with { Run = RunOptions.Default with { Device = "iPad Mini" } };

        await Assert.That(SessionRunSettings.Read(phone.Write())).IsEqualTo(phone);
        await Assert.That(SessionRunSettings.Read(desktop.Write())).IsEqualTo(desktop);

        // A run that acted as none says nothing of it, as every record of before the setting does.
        await Assert.That(desktop.Write()).DoesNotContain(RunSettingNames.Device);

        var unreadable = JsonNode.Parse(phone.Write())!.AsObject();

        unreadable[RunSettingNames.Device] = 7;

        await Assert.That(SessionRunSettings.Read(unreadable.ToJsonString())).IsNull();

        await Assert.That(SettingsHoldBack.Differences(phone, phone, new JsonObject { [RunSettingNames.Device] = Phone })).IsEmpty();
        await Assert.That(SettingsHoldBack.Differences(phone, tablet, new JsonObject { [RunSettingNames.Device] = "iPad Mini" }))
            .IsEquivalentTo((SettingDifference[])[new(RunSettingNames.Device, "'Pixel 7'", "'iPad Mini'", LeftOut: false)]);
        await Assert.That(SettingsHoldBack.Differences(phone, desktop with { Run = RunOptions.Default }, []))
            .IsEquivalentTo((SettingDifference[])[new(RunSettingNames.Device, "'Pixel 7'", "none", LeftOut: true)]);
        await Assert.That(SettingsHoldBack.Differences(desktop, phone, new JsonObject { [RunSettingNames.Device] = Phone }))
            .IsEquivalentTo((SettingDifference[])[new(RunSettingNames.Device, "none", "'Pixel 7'", LeftOut: false)]);

        await Assert.That(SettingsHoldBack.LastRunAsACall(phone)).EndsWith(", device: 'Pixel 7'");
        await Assert.That(SettingsHoldBack.LastRunAsACall(desktop)).EndsWith(", viewport: '1280x720'");
    }

    /// <summary>
    /// Against a <b>real</b> browser without a window, through the published server: a session
    /// made as an ordinary one and resumed as a phone comes back with every tab, its history and
    /// what the page kept for itself, and so it does at the resume after that, with every page
    /// reading the phone, and at the one that makes it an ordinary session again.
    /// </summary>
    /// <remarks>
    /// <b>Three tabs, because Playwright closes the first page it meets</b>, which was one of them
    /// at every restart before <see cref="DeviceTabs"/>, and not always the same one.
    /// </remarks>
    /// <param name="browser">The family.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task ASessionResumedAsAPhoneComesBackWithEveryTab(string browser)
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

        string[] tabs = ["one", "two", "three"];

        using var site = LoopbackSite.Start(tabs.Append("before").ToDictionary(name => name, _ => Tab, StringComparer.Ordinal), noStore: true);
        using var scratch = await ScratchDirectory.CreateAsync("device");

        await using var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, [Program.McpArgument], scratch.Path, PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var directory = Path.Combine(scratch.Path, "session");
        var made = await CallOkAsync(client, SessionToolSurface.Init, Settings(directory, device: null, new JsonObject { ["purpose"] = "the session the suite turns into a phone", ["browser"] = browser }));

        await Assert.That(made).Contains($"  viewport: {BrowserConfiguration.DefaultViewport} -- ", StringComparison.Ordinal);

        foreach (var name in tabs)
        {
            // Each tab has a page behind it, so that its history has something to bring back.
            _ = name == tabs[0]
                ? await CallOkAsync(client, "browser_navigate", In(directory, new JsonObject { ["url"] = site.Url("before") }))
                : await CallOkAsync(client, "browser_tabs", In(directory, new JsonObject { ["action"] = "new", ["url"] = site.Url("before") }));
            _ = await CallOkAsync(client, "browser_navigate", In(directory, new JsonObject { ["url"] = site.Url(name) }));
        }

        var ordinary = await ReadAsync(site, tabs, after: 0);

        await Assert.That(ordinary.Values.Select(read => read["page"]).Distinct().Single()).IsEqualTo(BrowserConfiguration.DefaultViewport.ToString());

        // Held back once, as every changed setting is, with nothing touched.
        _ = await CallOkAsync(client, SessionToolSurface.Close, new JsonObject { [SessionToolSurface.SessionParameter] = directory, [SessionToolSurface.WhyParameter] = "the suite ending the ordinary run" });

        var held = await client.RoundTripAsync("tools/call", new JsonObject { ["name"] = SessionToolSurface.Resume, ["arguments"] = Settings(directory, Phone, Why()) });

        await Assert.That((bool?)held["isError"] is true).IsTrue();
        await Assert.That(TextOf(held)).Contains($"- device: the last run had none, this call asks for '{Phone}'\n", StringComparison.Ordinal);

        for (var round = 1; round <= 2; round++)
        {
            var before = site.Requests.Count;
            var answer = await CallOkAsync(client, SessionToolSurface.Resume, Settings(directory, Phone, Why()));

            await Assert.That(answer).Contains($"  device: {Phone} -- ", StringComparison.Ordinal);

            // The list first, because a tab that is gone never says what it reads.
            var listed = UpstreamTab.ParseList(await CallOkAsync(client, "browser_tabs", In(directory, new JsonObject { ["action"] = "list" })));

            await Assert.That(listed.Select(tab => tab.Url)).IsEquivalentTo(tabs.Select(site.Url)).Because($"round {round}, {answer}");
            await Assert.That(listed.Count(tab => tab.IsCurrent)).IsEqualTo(1);

            var read = await ReadAsync(site, tabs, before);

            foreach (var name in tabs)
            {
                await Assert.That(read[name]["page"]).IsEqualTo("412x839");
                await Assert.That(read[name]["sharpness"]).IsEqualTo("2.625");
                await Assert.That(read[name]["finger"]).IsEqualTo("true");
                await Assert.That(read[name]["agent"]).IsEqualTo(DeviceCatalogue.Find(Phone)!.UserAgent);
                await Assert.That(read[name]["kept"]).IsEqualTo("true").Because($"round {round}, tab {name}");
                await Assert.That(int.Parse(read[name]["history"], System.Globalization.CultureInfo.InvariantCulture)).IsGreaterThan(1).Because($"round {round}, tab {name}");
            }

            // What a screenshot costs is the page's size and not the phone's sharpness.
            var picture = await client.RoundTripAsync("tools/call", new JsonObject { ["name"] = "browser_take_screenshot", ["arguments"] = In(directory, []) });
            var png = Convert.FromBase64String((string)picture["content"]!.AsArray().Single(part => (string?)part!["type"] is "image")!["data"]!);

            await Assert.That($"{BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16))}x{BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20))}").IsEqualTo("412x839");

            _ = await CallOkAsync(client, SessionToolSurface.Close, new JsonObject { [SessionToolSurface.SessionParameter] = directory, [SessionToolSurface.WhyParameter] = "the suite ending a run" });
        }

        // And an ordinary session again, held back once for the device it leaves out: the setting
        // that kept the phone's tabs stays in the profile and brings none of them back twice.
        var left = await client.RoundTripAsync("tools/call", new JsonObject { ["name"] = SessionToolSurface.Resume, ["arguments"] = Settings(directory, device: null, Why()) });

        await Assert.That((bool?)left["isError"] is true).IsTrue();
        await Assert.That(TextOf(left)).Contains($"- device: the last run had '{Phone}'", StringComparison.Ordinal);

        var asked = site.Requests.Count;

        _ = await CallOkAsync(client, SessionToolSurface.Resume, Settings(directory, device: null, Why()));

        var again = UpstreamTab.ParseList(await CallOkAsync(client, "browser_tabs", In(directory, new JsonObject { ["action"] = "list" })));

        await Assert.That(again.Select(tab => tab.Url)).IsEquivalentTo(tabs.Select(site.Url));
        await Assert.That((await ReadAsync(site, tabs, asked)).Values.Select(read => read["agent"]).Distinct().Single()).IsEqualTo(ordinary.Values.First()["agent"]);

        _ = await CallOkAsync(client, SessionToolSurface.Destroy, new JsonObject { ["directory"] = directory, [SessionToolSurface.WhyParameter] = "the suite done with the session" });
    }

    private static JsonObject Why() => new() { [SessionToolSurface.WhyParameter] = "the suite resuming the session as a phone" };

    /// <summary>The arguments of an init or a resume: what each states, the device, and its own.</summary>
    private static JsonObject Settings(string directory, string? device, JsonObject own)
    {
        var arguments = own.DeepClone().AsObject();

        arguments["directory"] = directory;
        arguments[RunSettingNames.Headed] = false;
        arguments[RunSettingNames.Transcript] = false;
        arguments[RunSettingNames.CaptureNetwork] = false;
        arguments[IdleSetting.ParameterName] = 10;

        if (device is not null)
        {
            arguments[RunSettingNames.Device] = device;
        }

        return arguments;
    }

    /// <summary>Waits until each of these tabs has said what it reads.</summary>
    /// <param name="site">The site.</param>
    /// <param name="tabs">The tabs.</param>
    /// <param name="after">How many requests the site had before.</param>
    /// <returns>What each read last.</returns>
    private static async Task<Dictionary<string, Dictionary<string, string>>> ReadAsync(LoopbackSite site, string[] tabs, int after)
    {
        var waited = Stopwatch.StartNew();

        while (true)
        {
            var read = site.Requests.Skip(after)
                .Where(request => request.Name == "read")
                .Select(request => JsonSerializer.Deserialize<Dictionary<string, string>>(request.Headers["x-tab"])!)
                .GroupBy(said => said["name"], StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);

            if (tabs.All(read.ContainsKey))
            {
                return read;
            }

            if (waited.Elapsed > TestDefaults.BrowserHang)
            {
                throw new TimeoutException($"only {string.Join(", ", read.Keys)} of the session's tabs said what they read");
            }

            await Task.Delay(25);
        }
    }

    private static JsonObject In(string session, JsonObject arguments)
    {
        arguments[SessionToolSurface.SessionParameter] = session;
        arguments[SessionToolSurface.WhyParameter] = "the suite driving a session that acts as a phone";

        return arguments;
    }

    private static async Task<JsonObject> CallAsync(McpTestHarness rig, string tool, JsonObject arguments) =>
        await rig.Client.RoundTripAsync("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments });

    private static async Task<string> CallOkAsync(RawStdioClient client, string tool, JsonObject arguments)
    {
        var result = await client.RoundTripAsync("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments });

        await Assert.That((bool?)result["isError"]).IsNotEqualTo(true).Because($"{tool}: {result.ToJsonString()}");

        return TextOf(result);
    }

    private static string TextOf(JsonObject result) =>
        string.Join(Environment.NewLine, (result["content"]?.AsArray() ?? []).Select(part => (string?)part!["text"]));

    /// <summary>What a description puts between quotes, which an apostrophe inside a word does not open.</summary>
    [GeneratedRegex("(?<= )'([^']+)'")]
    private static partial Regex Quoted();
}
