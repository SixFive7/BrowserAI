// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A session that acts as a phone or a tablet: the one setting that names the device, what a page reads of it,
/// and the tabs, which come back at a resume. Only sessions without a window run here, because a window would open
/// on the screen of whoever runs the suite.
/// </summary>
internal sealed partial class DeviceTests
{
    private const string Phone = "Pixel 7";

    /// <summary>
    /// A page that tells the site its own name, what it reads of the device, how long its history is and whether what
    /// it kept in <c>sessionStorage</c> is still there.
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
    /// The devices compiled into the binary are those of the payload's snapshot, and the names a tool gives as examples
    /// are among them, upright and on their side.
    /// </summary>
    [Test]
    public async Task TheBinaryKnowsTheDevicesOfThePayloadsPlaywright()
    {
        var snapshot = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "upstream", "snapshots", "tools-list.json")))!["devices"]!.AsObject();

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
    /// A device goes to the browser server by name, so the file says no size, and Chromium gets the device's user agent
    /// as a switch, which its first request already carries. The first page is an app window's where Playwright closes
    /// the first page, so that no tab is lost.
    /// </summary>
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

    /// <summary>Both tools refuse with what to do instead, and nothing is made.</summary>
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
            await Assert.That(LinesOf(wrong)).StartsWith("'device' = 'pixel7' is not a device Playwright knows by that name. Near it are 'Pixel 7', ");
            await Assert.That(LinesOf(wrong)).EndsWith("Nothing was created and nothing was changed.");

            var both = Settings(directory, Phone, own);

            both[RunSettingNames.Viewport] = "1280x720";

            var refused = await CallAsync(rig, tool, both);

            await Assert.That((bool?)refused["isError"] is true).IsTrue();
            await Assert.That(LinesOf(refused)).IsEqualTo(SessionErrors.DeviceAndViewport());
        }

        await Assert.That(Directory.Exists(directory)).IsFalse();
    }

    /// <summary>
    /// Whether the tabs of a phone's session are kept is read from Chromium's own settings, and anything else than the
    /// number that says so means no.
    /// </summary>
    [Test]
    [Arguments("""{"session":{"restore_on_startup":1}}""", "True")]
    [Arguments("""{"session":{"restore_on_startup":5}}""", "False")]
    [Arguments("""{"session":{"restore_on_startup":"1"}}""", "False")]
    [Arguments("""{"session":{"restore_on_startup":1.5}}""", "False")]
    [Arguments("""{"session":{"restore_on_startup":4294967297}}""", "False")]
    [Arguments("""{"session":{"restore_on_startup":null}}""", "False")]
    [Arguments("""{"session":{"restore_on_startup":[1]}}""", "False")]
    [Arguments("""{"session":{}}""", "False")]
    [Arguments("""{"session":7}""", "False")]
    [Arguments("""{"session":null}""", "False")]
    [Arguments("null", "False")]
    [Arguments("cut {", "False")]
    [Arguments("""{"session":{"restore_on_startup":1,"restore_on_startup":1}}""", "False")]
    public async Task TheTabsOfAPhoneAreKeptOnlyWhereChromiumsSettingSaysSo(string settings, string reads)
    {
        using var profile = await ScratchDirectory.CreateAsync("device-kept-tabs");

        _ = Directory.CreateDirectory(Path.Combine(profile.Path, "Default"));
        await File.WriteAllTextAsync(Path.Combine(profile.Path, "Default", "Secure Preferences"), settings);

        await Assert.That(await Json.ReadingAsync(async () => (await DeviceTabs.AreKeptAsync(profile.Path)).ToString())).IsEqualTo(reads);
    }

    /// <summary>
    /// The device of a run is in the record. A resume that leaves it out or names another says so once, and the size
    /// that comes with a device is not told as a second difference.
    /// </summary>
    [Test]
    public async Task TheDeviceIsRecordedAndComparedLikeEverySetting()
    {
        var desktop = new SessionRunSettings(false, false, false, RunOptions.Default with { Viewport = new ViewportSize(1280, 720) }, IdleSetting.Of(10));
        var phone = desktop with { Run = RunOptions.Default with { Device = Phone } };
        var tablet = desktop with { Run = RunOptions.Default with { Device = "iPad Mini" } };

        await Assert.That(SessionRunSettings.Read(phone.Write())).IsEqualTo(phone);
        await Assert.That(SessionRunSettings.Read(desktop.Write())).IsEqualTo(desktop);

        // A run that acted as no device says nothing of it, like a record written before the setting existed.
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
    /// Against a real browser: an ordinary session is resumed as a phone, twice, and then as an ordinary one again. Each
    /// time every tab is back, with its history and what its page kept. There are three tabs because Playwright closes
    /// the first page it meets, which <see cref="DeviceTabs"/> has to make up for, and it need not be the first tab.
    /// </summary>
    [Test]
    [Property("Ring", "Browser")]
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

        string[] tabs = ["one", "two", "three"];

        using var site = LoopbackSite.Start(tabs.Append("before").ToDictionary(name => name, _ => Tab, StringComparer.Ordinal), noStore: true);
        using var scratch = await ScratchDirectory.CreateAsync("device");

        await using var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, [Program.McpArgument], scratch.Path, PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var directory = Path.Combine(scratch.Path, "session");
        var made = LinesOf(await CallOkAsync(client, SessionToolSurface.Init, Settings(directory, device: null, new JsonObject { ["purpose"] = "the session the suite turns into a phone", ["browser"] = browser })));

        await Assert.That(made).Contains($"  viewport: {BrowserConfiguration.DefaultViewport} -- ", StringComparison.Ordinal);

        foreach (var name in tabs)
        {
            // Each tab has a page behind it, so that its history has something to bring back.
            _ = name == tabs[0]
                ? LinesOf(await CallOkAsync(client, "browser_navigate", In(directory, new JsonObject { ["url"] = site.Url("before") })))
                : LinesOf(await CallOkAsync(client, "browser_tabs", In(directory, new JsonObject { ["action"] = "new", ["url"] = site.Url("before") })));
            _ = await CallOkAsync(client, "browser_navigate", In(directory, new JsonObject { ["url"] = site.Url(name) }));
        }

        var ordinary = await ReadAsync(site, tabs, after: 0);

        await Assert.That(ordinary.Values.Select(read => read["page"]).Distinct().Single()).IsEqualTo(BrowserConfiguration.DefaultViewport.ToString());

        // Held back once, as every changed setting is, with nothing touched.
        _ = await CallOkAsync(client, SessionToolSurface.Close, new JsonObject { [SessionToolSurface.SessionParameter] = directory, [SessionToolSurface.WhyParameter] = "the suite ending the ordinary run" });

        var held = await client.RoundTripAsync("tools/call", new JsonObject { ["name"] = SessionToolSurface.Resume, ["arguments"] = Settings(directory, Phone, Why()) });

        await Assert.That((bool?)held["isError"] is true).IsTrue();
        await Assert.That(LinesOf(held)).Contains($"- device: the last run had none, this call asks for '{Phone}'\n", StringComparison.Ordinal);

        for (var round = 1; round <= 2; round++)
        {
            var before = site.Requests.Count;
            var answer = LinesOf(await ResumeOkAsync(client, Settings(directory, Phone, Why())));

            await Assert.That(answer).Contains($"  device: {Phone} -- ", StringComparison.Ordinal);

            // The list first, because a tab that is gone never says what it reads.
            await EveryTabIsListedAsync(client, directory, site, tabs);

            var read = await ReadAsync(site, tabs, before);
            var listed = await ListAsync(client, directory);

            await Assert.That(ReopenedOf(listed, answer)).IsEquivalentTo(tabs.Select(site.Url)).Because($"round {round}, {answer}");
            await Assert.That(listed.Count(tab => tab.IsCurrent)).IsEqualTo(1);

            foreach (var name in tabs)
            {
                await Assert.That(read[name]["page"]).IsEqualTo("412x839");
                await Assert.That(read[name]["sharpness"]).IsEqualTo("2.625");
                await Assert.That(read[name]["finger"]).IsEqualTo("true");
                await Assert.That(read[name]["agent"]).IsEqualTo(DeviceCatalogue.Find(Phone)!.UserAgent);
                await Assert.That(read[name]["kept"]).IsEqualTo("true").Because($"round {round}, tab {name}");
                await Assert.That(int.Parse(read[name]["history"], System.Globalization.CultureInfo.InvariantCulture)).IsGreaterThan(1).Because($"round {round}, tab {name}");
            }

            // A screenshot has the page's size, without the phone's sharpness. It is asked for again while
            // Playwright's limit for one runs out, because that answer has no picture in it.
            var picture = await AskedAgain.WhileUpstreamsTimeRunsOutAsync("browser_take_screenshot", () => client.EnvelopeAsync("tools/call", new JsonObject { ["name"] = "browser_take_screenshot", ["arguments"] = In(directory, []) }));

            await Assert.That((bool?)picture.Envelope["result"]?["isError"]).IsNotEqualTo(true).Because(picture.Said);

            var images = picture.Envelope["result"]?["content"]?.AsArray().Where(part => (string?)part!["type"] is "image").ToList() ?? [];

            await Assert.That(images.Count).IsEqualTo(1).Because(picture.Said);

            var png = Convert.FromBase64String((string)images[0]!["data"]!);

            await Assert.That($"{BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16))}x{BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20))}").IsEqualTo("412x839");

            _ = await CallOkAsync(client, SessionToolSurface.Close, new JsonObject { [SessionToolSurface.SessionParameter] = directory, [SessionToolSurface.WhyParameter] = "the suite ending a run" });
        }

        // An ordinary session again, held back once for the device it leaves out. The setting that kept the
        // phone's tabs stays in the profile and brings none of them back twice.
        var left = await client.RoundTripAsync("tools/call", new JsonObject { ["name"] = SessionToolSurface.Resume, ["arguments"] = Settings(directory, device: null, Why()) });

        await Assert.That((bool?)left["isError"] is true).IsTrue();
        await Assert.That(LinesOf(left)).Contains($"- device: the last run had '{Phone}'", StringComparison.Ordinal);

        var asked = site.Requests.Count;

        var ended = LinesOf(await ResumeOkAsync(client, Settings(directory, device: null, Why())));

        await EveryTabIsListedAsync(client, directory, site, tabs);
        await Assert.That((await ReadAsync(site, tabs, asked)).Values.Select(read => read["agent"]).Distinct().Single()).IsEqualTo(ordinary.Values.First()["agent"]);
        await Assert.That(ReopenedOf(await ListAsync(client, directory), ended)).IsEquivalentTo(tabs.Select(site.Url)).Because(ended);

        _ = await CallOkAsync(client, SessionToolSurface.Destroy, new JsonObject { ["directory"] = directory, [SessionToolSurface.WhyParameter] = "the suite done with the session" });
    }

    /// <summary>
    /// A resume of a phone is asked for again only when Playwright's time ran out while its tabs were prepared, and not
    /// for ever: a browser that never gets that far is a fault, however busy the PC is.
    /// </summary>
    [Test]
    public async Task AResumeOfAPhoneIsAskedForAgainForThatOneReasonAndNotForEver()
    {
        _ = Patience.KeepApart();

        static JsonObject refusal(string why) => new()
        {
            ["isError"] = true,
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = SessionErrors.BrowserRuntimeDidNotStart(@"C:\phone", why) }),
        };

        const string RanOut = "TimeoutError: page.goto: Timeout 30000ms exceeded.";

        var notPrepared = refusal(SessionErrors.TabsOfADeviceNotKept(RanOut));
        var opened = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "Session ready." }) };
        var asked = 0;

        await Assert.That(await ResumeOkAsync(() => Task.FromResult(asked++ is 0 ? notPrepared : opened), static () => string.Empty, new ManualClock())).IsSameReferenceAs(opened);
        await Assert.That(asked).IsEqualTo(2);

        // Each one uses up a third of the limit here, so the third is the last. From here on, one request too many is
        // answered with a session that opened, so that a helper which does not stop fails the test and does not hang it.
        var clock = new ManualClock();

        asked = 0;

        var never = await Assert.ThrowsAsync<InvalidOperationException>(() => ResumeOkAsync(
            () =>
            {
                asked++;
                clock.Advance(TestDefaults.BrowserHang / 3);
                return Task.FromResult(asked <= 3 ? notPrepared : opened);
            },
            static () => "what the program wrote",
            clock));

        await Assert.That(asked).IsEqualTo(3);
        await Assert.That(never!.Message).Contains("refused 3x").And.Contains(RanOut).And.Contains("what the program wrote");

        // The same words about something else, and something else about the same step: neither is asked for again.
        var notClosed = $"its browser did not close within {SessionErrors.Duration(SessionTimes.BrowserCloseCap)}";

        foreach (var (why, says) in new[] { (RanOut, RanOut), (SessionErrors.TabsOfADeviceNotKept(notClosed), notClosed) })
        {
            asked = 0;

            var other = await Assert.ThrowsAsync<InvalidOperationException>(() => ResumeOkAsync(
                () => Task.FromResult(asked++ is 0 ? refusal(why) : opened),
                static () => string.Empty,
                new ManualClock()));

            await Assert.That(asked).IsEqualTo(1);
            await Assert.That(other!.Message).Contains(says);
        }
    }

    private static Task<JsonObject> ResumeOkAsync(RawStdioClient client, JsonObject arguments) =>
        ResumeOkAsync(() => CallAsync(client, SessionToolSurface.Resume, arguments.DeepClone().AsObject()), client.StandardErrorSoFar, TimeProvider.System);

    /// <summary>
    /// Resumes, and asks again while the answer is that a time of Playwright ran out as the tabs were prepared. That drives
    /// a page of Chromium in a browser that has only just started, and on a very busy PC it takes longer than Playwright
    /// allows. All of it together gets <see cref="TestDefaults.BrowserHang"/>.
    /// </summary>
    /// <param name="ask">Makes the resume once.</param>
    /// <param name="written">What the program wrote about it, for the failure.</param>
    /// <param name="clock">What the limit is counted on.</param>
    private static async Task<JsonObject> ResumeOkAsync(Func<Task<JsonObject>> ask, Func<string> written, TimeProvider clock)
    {
        var began = clock.GetTimestamp();

        for (var asked = 1; ; asked++)
        {
            var answer = await ask();

            if ((bool?)answer["isError"] is not true)
            {
                return answer;
            }

            var refused = LinesOf(answer);

            if (PreparingRanOut().Match(refused) is not { Success: true } ranOut || clock.GetElapsedTime(began) >= TestDefaults.BrowserHang)
            {
                throw new InvalidOperationException($"The resume was refused {asked.ToString(CultureInfo.InvariantCulture)}x, the last time with: {refused}{Environment.NewLine}{written()}");
            }

            Patience.AskedAgain($"{SessionToolSurface.Resume} of a phone", $"{ranOut.Groups["limit"].Value} ms");
        }
    }

    /// <summary>The refusal of <see cref="SessionErrors.TabsOfADeviceNotKept"/>, with Playwright's own words for a time that ran out.</summary>
    [GeneratedRegex(@"The session's tabs could not be prepared for a browser that acts as a phone or a tablet \([^\n]*Timeout (?<limit>\d+)ms exceeded")]
    private static partial Regex PreparingRanOut();

    /// <summary>
    /// The addresses of the tabs that the browser brought back. A resume whose tabs were not all up within its wait
    /// closes nothing and says so, and then the page the browser starts on is still the first tab.
    /// </summary>
    private static IEnumerable<string> ReopenedOf(IReadOnlyList<UpstreamTab> listed, string resumed)
    {
        var closedNothing = resumed.Contains("BrowserAI closed nothing", StringComparison.Ordinal)
            || resumed.Contains("BrowserAI asked the browser to close the blank page", StringComparison.Ordinal)
            || resumed.Contains("BrowserAI got no new list of its tabs in time", StringComparison.Ordinal)
            || resumed.Contains("no tab of the session's last run had come up after", StringComparison.Ordinal);

        if (!closedNothing || listed is not [{ Url: "about:blank" }, ..])
        {
            return listed.Select(tab => tab.Url);
        }

        TestContext.Current?.OutputWriter.WriteLine($"the resume's wait of {SessionTimes.TabRestoreWait.TotalSeconds} s ended before every tab was up, so its blank page stands beside them");

        return listed.Skip(1).Select(tab => tab.Url);
    }

    private static async Task<IReadOnlyList<UpstreamTab>> ListAsync(RawStdioClient client, string directory) =>
        UpstreamTab.ParseList(LinesOf(await CallOkAsync(client, "browser_tabs", In(directory, new JsonObject { ["action"] = "list" }))));

    /// <summary>
    /// Lists the session's tabs until each of these is among them. The first call after a resume starts Chromium, and
    /// when an ordinary Chromium reopens the tabs after Playwright has connected, Playwright waits for the first only.
    /// </summary>
    private static async Task EveryTabIsListedAsync(RawStdioClient client, string directory, LoopbackSite site, string[] tabs)
    {
        var waited = Stopwatch.StartNew();

        while (true)
        {
            var listed = await ListAsync(client, directory);

            if (tabs.All(name => listed.Any(tab => tab.Url == site.Url(name))))
            {
                Patience.WaitedFor("every tab of the last run is listed", waited.Elapsed);
                return;
            }

            if (waited.Elapsed > TestDefaults.ProcessHang)
            {
                throw new TimeoutException($"{Patience.RanOut("every tab of the last run is listed", waited.Elapsed, TestDefaults.ProcessHang)}; the last list was: {string.Join(", ", listed.Select(tab => tab.Url))}");
            }

            await Task.Delay(25);
        }
    }

    private static JsonObject Why() => new() { [SessionToolSurface.WhyParameter] = "the suite resuming the session as a phone" };

    /// <summary>The arguments of an init or a resume: what each has to state, the device, and its own.</summary>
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

    /// <summary>
    /// Waits until each of these tabs has said what it reads, in a request later than the first
    /// <paramref name="after"/>, and gives what each said last.
    /// </summary>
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
                Patience.WaitedFor("every tab says what it reads", waited.Elapsed);
                return read;
            }

            if (waited.Elapsed > TestDefaults.BrowserHang)
            {
                throw new TimeoutException($"{Patience.RanOut("every tab says what it reads", waited.Elapsed, TestDefaults.BrowserHang)}; only {string.Join(", ", read.Keys)} did");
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

    /// <summary>What a description puts between quotes. An apostrophe inside a word opens no quote.</summary>
    [GeneratedRegex("(?<= )'([^']+)'")]
    private static partial Regex Quoted();
}
