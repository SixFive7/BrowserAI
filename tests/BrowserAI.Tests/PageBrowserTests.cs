// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrowserAI.Page;
using BrowserAI.Page.Start;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets;

namespace BrowserAI.Tests;

/// <summary>
/// BrowserAI's page in a real browser, Chromium and Firefox: what raw HTTP cannot show, such as the
/// headers a browser's <c>fetch</c> really sends, the script under its own content security policy, and
/// what is drawn.
/// </summary>
/// <remarks>
/// <para>
/// The browser is a hidden one of BrowserAI's own published server, so nothing reaches the screen. The
/// page is served from this test host, with stand-ins for the update, the servers and the desktop.
/// </para>
/// <para>
/// Whether a replaced tab closes is the browser's decision. The HTML standard lets a script close a tab
/// only when a script opened it or its history holds one document. A tab this suite can reach holds
/// two, the blank page and ours: Chromium leaves it open after <c>window.close()</c> and Firefox closes
/// it. So the test wraps <c>window.close</c> in the old tab and takes either answer: the tab is gone,
/// or the wrapper was called.
/// </para>
/// </remarks>
internal sealed class PageBrowserTests
{
    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task InARealBrowserThePageConnectsPostsThroughTheGateAndAsksToCloseWhenReplaced(string browser)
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

        await using var rig = await PageRig.CreateAsync();
        using var scratch = await ScratchDirectory.CreateAsync($"page-browser-{browser}");

        // The setup page, because the button that is clicked is on it.
        var first = await rig.HandOutAsync(PageKind.Setup);
        var session = Path.Combine(scratch.Path, "page-session");

        await using var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, PublishedSlice.Mcp, scratch.Path, PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var page = await PageInABrowser.OpenAsync(client, session, browser, "the suite opening BrowserAI's own page in a headless browser");

        try
        {
            await page.NavigateAsync(first);

            // The page's own script opened its stream: the background counts a tab.
            await page.ConnectsAsync(rig);
            await Assert.That(await page.EvaluateAsync("() => document.querySelector('.version').textContent")).Contains("9.0.0");
            await Assert.That(await page.EvaluateAsync("() => document.querySelector('h1').textContent")).Contains("Your AI apps");

            // The browser followed the swap: the address bar holds the plain address, and the token is in a cookie
            // that no script can read.
            await Assert.That(await page.EvaluateAsync("() => 'at=' + location.href")).Contains("at=" + PlainAddressOf(first));
            await Assert.That(await page.EvaluateAsync("() => 'at=' + location.href")).DoesNotContain(rig.Gate.Token);
            await Assert.That(await page.EvaluateAsync("() => 'cookies=' + document.cookie + '.'")).DoesNotContain(rig.Gate.Token);

            // A button, clicked in the page, posts through the gate: the registration, which the rig's first read
            // refused, is read again, and this time it reads.
            var registration = (FakeRegistration)rig.Registration;

            await page.ShowsAsync("() => document.querySelector('button[data-action=\"read-registration\"]') ? 'there' : ''", "there");

            var reads = registration.Reads;

            registration.State = new AppState
            {
                Version = "9.0.0",
                InstallRoot = null,
                DataRoot = scratch.Path,
                ServerCommand = null,
                ServerRefusal = null,
                Clients = [],
            };

            _ = await page.EvaluateAsync("() => { document.querySelector('button[data-action=\"read-registration\"]').click(); return 'clicked'; }");

            // Until the read arrives or the page says that the gate refused its request, so a refusal fails here
            // at once and not when the hang detector runs out.
            await page.ShowsAsync(
                "() => 'banner=' + (document.getElementById('banner').hidden ? 'hidden' : document.getElementById('banner').textContent)",
                banner => registration.Reads > reads || banner.Contains("did not take", StringComparison.Ordinal),
                "the button asks for a read");
            await Assert.That(registration.Reads).IsGreaterThan(reads);

            // The answer came back into the page through its stream.
            await page.ShowsAsync("() => document.querySelector('main').textContent", "Read at");

            // The old tab's close is wrapped, so that a call to it can be seen in a browser that keeps the tab
            // (see the class).
            _ = await page.EvaluateAsync(
                "() => { const close = window.close.bind(window); window.close = () => { document.documentElement.dataset.closeAsked = 'yes'; close(); }; return 'wrapped'; }");

            // A second Start Menu click: a new tab with a new address. The first tab is told it was replaced and
            // asks to close itself.
            var second = await rig.HandOutAsync();

            _ = await CallAsync(client, "browser_tabs", new JsonObject
            {
                ["action"] = "new",
                ["url"] = second,
                [SessionToolSurface.SessionParameter] = session,
                [SessionToolSurface.WhyParameter] = "the suite opening the newer address in a new tab, the way a second Start Menu click does",
            });

            // The old tab is gone, or it is still there and its script asked to close it.
            var tabs = string.Empty;

            await Assert.That(await WaitForAsync(async () =>
            {
                tabs = await TabsAsync(client, session);

                if (IndexOf(tabs, PlainAddressOf(first)) is not { } index)
                {
                    return true;
                }

                await SelectAsync(client, session, index);

                return (await page.EvaluateAsync("() => 'asked=' + (document.documentElement.dataset.closeAsked ?? 'no')")).Contains("asked=yes", StringComparison.Ordinal);
            })).IsTrue().Because($"the old tab was told that it was replaced: {tabs}");

            await Assert.That(rig.Page.Tabs?.Connected).IsEqualTo(1);

            // Asked until the newer tab is in the list: a list made while the old tab closes is refused, and names no tab.
            int? newer = null;
            var listed = string.Empty;

            await Assert.That(await WaitForAsync(async () =>
            {
                newer = IndexOf(listed = await TabsAsync(client, session), PlainAddressOf(second));
                return newer is not null;
            })).IsTrue().Because(listed);

            await SelectAsync(client, session, newer!.Value);
            await Assert.That(await page.EvaluateAsync("() => document.body.dataset.tab")).Contains("2");
        }
        finally
        {
            await page.EndAsync();
        }
    }

    /// <summary>
    /// Eight, because a browser opens at most six ordinary connections to one address. A tab that held one
    /// of those would leave none for the seventh tab, nor for a button in the first six. A WebSocket is
    /// counted apart in both browsers.
    /// </summary>
    /// <remarks>
    /// This also holds that the page's content security policy lets its own WebSocket through, because a
    /// tab that could not open one is never connected.
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task InARealBrowserEightCopiesOfOneTabStayConnectedAndAButtonWorksInEach(string browser)
    {
        const int Copies = 8;
        const string ReadAt = "() => 'at=' + (document.querySelector('.read-at')?.firstChild.textContent ?? '')";

        await InABrowserAsync(browser, async (rig, client, session, page) =>
        {
            var registration = (FakeRegistration)rig.Registration;

            registration.State = new AppState
            {
                Version = "9.0.0",
                InstallRoot = null,
                DataRoot = rig.Facts.DataRoot,
                ServerCommand = null,
                ServerRefusal = null,
                Clients = [],
            };

            var first = await rig.HandOutAsync(PageKind.Setup);

            await page.NavigateAsync(first);

            // A link of the page opened in a new tab is the plain address with the same number.
            for (var copy = 1; copy < Copies; copy++)
            {
                await page.DoAsync("browser_tabs", new JsonObject { ["action"] = "new", ["url"] = PlainAddressOf(first) });
            }

            await page.ConnectsAsync(rig, Copies);

            for (var copy = 0; copy < Copies; copy++)
            {
                await SelectAsync(client, session, copy);

                var reads = registration.Reads;

                // Clicked again while a read is under way, because one asked for then starts none.
                await pressUntilAsync(copy, () => Task.FromResult(registration.Reads > reads));

                await Assert.That(await page.EvaluateAsync("() => 'banner=' + (document.getElementById('banner').hidden ? 'hidden' : document.getElementById('banner').textContent)")).Contains("banner=hidden");
            }

            // One more read, at a time of its own, asked for in the last copy and shown in each. The clock stands still
            // after this move, so every read that is asked for from here on has this time.
            rig.Clock.Advance(TimeSpan.FromMinutes(5));

            var readNow = $"at=Read at {PageWords.ClockToTheSecond(rig.Clock.GetUtcNow())}.";

            await pressUntilAsync(Copies - 1, async () => (await page.EvaluateAsync(ReadAt)).Contains(readNow, StringComparison.Ordinal));

            for (var copy = 0; copy < Copies; copy++)
            {
                await SelectAsync(client, session, copy);
                await page.ShowsAsync(ReadAt, readNow, because: $"copy {copy} is sent what the last one asked for");
            }

            await page.DoAsync("browser_tabs", new JsonObject { ["action"] = "close", ["index"] = Copies - 1 });
            await page.ConnectsAsync(rig, Copies - 1);

            // Presses the button of the copy that is in front until something has come of it. A second press is normal,
            // and the output says how many there were.
            async Task pressUntilAsync(int copy, Func<Task<bool>> isDoneAsync)
            {
                var (presses, last) = (0, string.Empty);

                await Assert.That(await WaitForAsync(async () =>
                {
                    presses++;
                    last = await page.EvaluateAsync("() => { const button = document.querySelector('button[data-action=\"read-registration\"]'); button?.click(); return button ? 'clicked' : 'no button'; }");
                    return await isDoneAsync();
                })).IsTrue().Because($"the button of copy {copy} asks for a read. It was pressed {presses} times, and the last press answered: {last}");

                if (presses > 1)
                {
                    await TestContext.Current!.OutputWriter.WriteLineAsync($"the button of copy {copy} was pressed {presses} times");
                }
            }
        });
    }

    /// <summary>A browser that has the page open sends its cookie to no other server on this PC.</summary>
    /// <remarks>
    /// The other server is on another port of <c>127.0.0.1</c>, which is the same site to a browser and
    /// has the same cookies. It is visited in the page's own tab, and asked again by a script of its own.
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task InARealBrowserNoOtherServerOfThisPcIsSentThePagesCookie(string browser)
    {
        await InABrowserAsync(browser, async (rig, client, session, page) =>
        {
            using var other = LoopbackSite.Start();

            foreach (var url in new[] { await rig.HandOutAsync(), other.Url("elsewhere") })
            {
                await page.NavigateAsync(url);

                // The page connected its stream through the cookie, so the browser has it.
                await page.ConnectsAsync(rig, url == other.Url("elsewhere") ? 0 : 1);
            }

            await Assert.That(await page.EvaluateAsync("async () => 'asked=' + (await fetch('/events', { credentials: 'include' })).status")).Contains("asked=200");

            var asked = other.Requests.Where(static request => request.Name is "elsewhere" or "events").ToList();

            await Assert.That(asked.Count).IsEqualTo(2);
            await Assert.That(asked.Where(static request => request.Headers.ContainsKey("Cookie"))).IsEmpty();
        });
    }

    /// <summary>A browser does not open a WebSocket again by itself, so the page's script has to.</summary>
    /// <remarks>
    /// The listener that comes back is a stand-in. A real one has a token of its own, and an old tab is let
    /// in again only once this browser has been handed that one. The stand-in first refuses each WebSocket,
    /// as security software does that lets HTTP through and no WebSocket, and the tab says that it stands
    /// still. Then it takes one and says one thing on it, which the tab shows.
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task InARealBrowserATabSaysThatBrowserAIIsGoneAndIsConnectedAgainOnceItIsBack(string browser)
    {
        const string Banner = "() => 'banner=' + (document.getElementById('banner').hidden ? 'hidden' : document.getElementById('banner').textContent)";
        const string Said = "The stream is open again.";

        await InABrowserAsync(browser, async (rig, client, session, page) =>
        {
            await page.NavigateAsync(await rig.HandOutAsync());

            await page.ConnectsAsync(rig);
            await Assert.That(await page.EvaluateAsync(Banner)).Contains("banner=hidden");

            var port = rig.Gate.Port;
            var eventsAt = rig.Gate.CookiePath + "events";

            // The PC's clock is set back an hour, as this tab sees it. The tab asks again after seconds all the same.
            _ = await page.EvaluateAsync("() => { const real = Date.now; Date.now = () => real() - 3600000; return 'set back'; }");

            // With nothing said to the tab first, as when the background was ended.
            await rig.Page.DisposeAsync();

            // Windows gave the rig this port and can give it to another program now, so it is taken again at once.
            // Nothing listens on it before the stand-in does, and Windows refuses the tab until then.
            using var kept = SocketTransportOptions.CreateDefaultBoundListenSocket(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, port));

            await page.ShowsAsync(Banner, "BrowserAI is not answering this page.");

            var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());

            _ = builder.WebHost.UseKestrelCore()
                .UseSockets(options => options.CreateBoundListenSocket = _ => kept)
                .ConfigureKestrel(options => options.Listen(System.Net.IPAddress.Loopback, port));

            await using var back = builder.Build();

            var takes = new TaskCompletionSource();

            _ = back.UseWebSockets();
            back.Run(async context =>
            {
                if (context.WebSockets.IsWebSocketRequest && !takes.Task.IsCompleted)
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }

                if (!context.WebSockets.IsWebSocketRequest)
                {
                    context.Response.StatusCode = context.Request.Path == eventsAt ? StatusCodes.Status426UpgradeRequired : StatusCodes.Status404NotFound;
                    return;
                }

                using var socket = await context.WebSockets.AcceptWebSocketAsync();

                await socket.SendAsync(System.Text.Encoding.UTF8.GetBytes($"{{\"event\":\"closing\",\"data\":{{\"sentence\":\"{Said}\"}}}}"), WebSocketMessageType.Text, endOfMessage: true, context.RequestAborted);
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, context.RequestAborted);
            });

            await back.StartAsync();

            await page.ShowsAsync(Banner, "keeps this page from staying up to date");

            takes.SetResult();

            await page.ShowsAsync(Banner, Said);
        });
    }

    /// <summary>
    /// The storage page counts the age of its sizes on by the time that passes, also when the PC's clock is set back while
    /// the tab is open.
    /// </summary>
    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task InARealBrowserTheAgeOfTheSizesGoesOnWhenTheClockIsSetBack(string browser)
    {
        const string Age = "() => 'age=' + document.querySelector('[data-measured-at]')?.textContent";

        await InABrowserAsync(browser, async (rig, client, session, page) =>
        {
            // The tab goes by the PC's own time of day.
            rig.Clock.SetTheWallClock(DateTimeOffset.UtcNow - rig.Clock.GetUtcNow());
            rig.Folders.Folders = [new SessionFolder(OpaqueId.Of(session), session, 1024)];
            rig.Folders.At = rig.Clock.GetUtcNow();

            await page.NavigateAsync(await rig.HandOutAsync(PageKind.Storage));

            var measured = $"age=Measured at {PageWords.ClockToTheSecond(rig.Folders.At)}";

            await page.ConnectsAsync(rig);
            await page.ShowsAsync(Age, measured);

            // From here on this tab's clocks stand at five seconds after the measurement, however long the browser took to
            // start and takes to answer.
            _ = await page.EvaluateAsync("() => { const date = Number(document.querySelector('[data-measured-at]').dataset.measuredAt) + 5000; const count = date - (Date.now() - performance.now()); Date.now = () => date; performance.now = () => count; return 'stands still'; }");
            await page.ShowsAsync(Age, measured + ".");

            // Ten minutes pass for this tab, and the clock is set back an hour meanwhile.
            _ = await page.EvaluateAsync("() => { const date = Date.now(); const count = performance.now(); Date.now = () => date - 3000000; performance.now = () => count + 600000; return 'set back'; }");
            await page.ShowsAsync(Age, measured + ", 10 min ago.");
        });
    }

    /// <summary>
    /// An entry of the changelog that a person has open stays open, with the keyboard on it or on a link in it, when
    /// another conversation starts a session and the page is drawn again.
    /// </summary>
    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task InARealBrowserAnOpenEntryOfTheChangelogStaysOpenWhenAStateComes(string browser) =>
        await InABrowserAsync(
            browser,
            async (rig, client, session, page) =>
            {
                await page.NavigateAsync(await rig.HandOutAsync(PageKind.Changelog));

                await page.ConnectsAsync(rig);

                // The states a tab gets as it connects come before the entry is opened.
                rig.Clock.Advance(BrowserAI.Page.PageService.HoldsWatchPeriod);

                _ = await page.EvaluateAsync(
                    "() => { const headline = document.querySelectorAll('details.entry > summary')[1];"
                    + " headline.click(); headline.focus(); document.querySelector('#main > *').dataset.old = 'yes'; return 'opened'; }");

                await drawnAnewAsync(PageBoardTests.Busy());
                await Assert.That(await page.EvaluateAsync(OpenAndFocus)).Contains("open=<The second.> focus=<The second.>");

                // A link in the text of the entry, which has no id of its own.
                _ = await page.EvaluateAsync(
                    "() => { [...document.querySelectorAll('details.entry[open] a')].find((link) => link.textContent === 'its home').focus();"
                    + " document.querySelector('#main > *').dataset.old = 'yes'; return document.activeElement.textContent; }");

                await drawnAnewAsync(PageBoardTests.Snapshot([], []));
                await Assert.That(await page.EvaluateAsync(OpenAndFocus)).Contains("open=<The second.> focus=<its home>");

                async Task drawnAnewAsync(SessionsSnapshot sessions)
                {
                    rig.Sessions.Snapshot = sessions;
                    rig.Clock.Advance(BrowserAI.Page.PageService.HoldsWatchPeriod);

                    await page.ShowsAsync("() => 'mark=' + (document.querySelector('[data-old]') ? 'kept' : 'gone')", "mark=gone");
                }
            },
            new ChangelogSection("9.0.0", "2026-10-10", "### Fixed\n\n- **The first.** One detail.\n- **The second.** Another detail, with [a page](https://example.invalid/a) and [its home](https://example.invalid/home).\n"));

    /// <summary>Which entries of the changelog are open, and what has the keyboard.</summary>
    private const string OpenAndFocus =
        "() => 'open=<' + [...document.querySelectorAll('details.entry[open]')].map((entry) => entry.querySelector('summary').textContent.trim()).join('|')"
        + " + '> focus=<' + (document.activeElement ? document.activeElement.textContent.trim() : '') + '>'";

    /// <summary>
    /// A window too narrow for the map shows each session's CPU and memory in the list, and a new reading
    /// reaches them. The line about the browser's question stands under the first folder link that shows: in
    /// the list, and in a wide window in the panel of the card that is chosen.
    /// </summary>
    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task InARealBrowserANarrowWindowShowsWhatASessionUsesAndTheLineAboutTheBrowsersQuestion(string browser)
    {
        const long MiB = 1024 * 1024;
        const string Hint =
            "() => { const lines = [...document.querySelectorAll('.link-hint')]; const line = lines[0];"
            + " return 'hints=' + lines.length + (line ? ' shows=' + (line.offsetParent !== null) + ' list=' + (line.closest('.sess') === document.querySelector('.list-view .sess'))"
            + " + ' panel=' + (line.closest('.inspect') || { id: 'none' }).id : ''); }";

        var checkout = OpaqueId.Of(PageBoardTests.CheckoutRounding);
        var figures = $"() => ['cpu', 'own'].map((name) => document.querySelector('#d-sess-{checkout} [data-usage=\"s:{checkout}:' + name + '\"]')).map((figure) => figure && figure.checkVisibility() ? figure.textContent : 'not shown').join(' ')";

        await InABrowserAsync(
            browser,
            async (rig, client, session, page) =>
            {
                async Task resizeAsync(int width) =>
                    await page.ResizeAsync(width, 900);

                async Task hintIsAsync(string expected, string because) =>
                    await page.ShowsAsync(Hint, expected, because: because, patience: TestDefaults.InProcessHang);

                rig.Sessions.Snapshot = PageBoardTests.Busy();
                rig.Usage.Reading = new UsageReading(new ProcessCounters(0, 0, 0), [], [new SessionReading(checkout, 0, 405 * MiB, 133 * MiB, 141 * MiB)], 4);

                await resizeAsync(1100);

                await page.NavigateAsync(await rig.HandOutAsync(PageKind.Sessions));

                await page.ConnectsAsync(rig);

                _ = await page.EvaluateAsync($"() => {{ document.getElementById('d-sess-{checkout}-s').click(); return 'opened'; }}");

                await page.ShowsAsync(figures, "538 MB", because: "the list is all that a narrow window shows", patience: TestDefaults.InProcessHang);

                // 2,080,000 ticks more in two seconds on four processors are 2.6% of the PC.
                rig.Usage.Reading = new UsageReading(new ProcessCounters(0, 0, 0), [], [new SessionReading(checkout, 2_080_000, 605 * MiB, 133 * MiB, 141 * MiB)], 4);
                rig.Clock.Advance(BrowserAI.Page.PageService.UsageInterval);

                await page.ShowsAsync(figures, "2.6% 738 MB", because: "a new reading reaches the list too", patience: TestDefaults.InProcessHang);

                await hintIsAsync("hints=1 shows=true list=true panel=none", "the first folder link that shows is the list's");

                await resizeAsync(1440);
                await hintIsAsync("hints=0", "the map shows no folder link until a card is chosen");

                _ = await page.EvaluateAsync($"() => {{ document.getElementById('n-s-{checkout}').click(); return 'chosen'; }}");
                await hintIsAsync($"hints=1 shows=true list=false panel=inspect-s-{checkout}", "the chosen card's panel has the only folder link that shows");

                await resizeAsync(1100);
                await hintIsAsync("hints=1 shows=true list=true panel=none", "the map is hidden again, with the panel");
            },
            facts: facts => facts with { LinkScheme = "browserai-test" });
    }

    /// <summary>
    /// The page says that Windows did not open a folder. The word stays while a new state is drawn, is in view
    /// also further down the page, and goes with the next press.
    /// </summary>
    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task InARealBrowserAFolderThatDoesNotOpenIsSaidUntilTheNextPress(string browser)
    {
        const string Press = "() => { document.getElementById('b-open-folder-logs').click(); return 'pressed'; }";
        const string Banner =
            "() => { const banner = document.getElementById('banner'); const box = banner.getBoundingClientRect();"
            + " return 'view=' + (box.height > 0 && box.top >= 0 && box.bottom <= innerHeight) + ' banner=' + (banner.hidden ? 'hidden' : banner.textContent); }";
        const string Said = "banner=Windows did not open the folder ";

        await InABrowserAsync(browser, async (rig, client, session, page) =>
        {
            rig.Host.Opens = false;

            await page.ResizeAsync(1100, 500);

            await page.NavigateAsync(await rig.HandOutAsync());

            await page.ConnectsAsync(rig);

            // The states a tab gets as it connects come before the press.
            rig.Clock.Advance(BrowserAI.Page.PageService.HoldsWatchPeriod);

            _ = await page.EvaluateAsync(Press);

            await page.ShowsAsync(Banner, Said, because: "the person clicked, and no folder opens", patience: TestDefaults.InProcessHang);

            _ = await page.EvaluateAsync("() => { document.querySelector('#main > *').dataset.old = 'yes'; return 'marked'; }");

            rig.Sessions.Snapshot = PageBoardTests.Busy();
            rig.Clock.Advance(BrowserAI.Page.PageService.HoldsWatchPeriod);

            await page.ShowsAsync("() => 'mark=' + (document.querySelector('[data-old]') ? 'kept' : 'gone')", "mark=gone");
            await Assert.That(await page.EvaluateAsync(Banner)).Contains(Said).Because("a new state can come a moment after the answer");

            await Assert.That(await page.EvaluateAsync("() => { window.scrollTo(0, document.documentElement.scrollHeight); return 'down=' + (window.scrollY > 200); }")).Contains("down=true");
            await Assert.That(await page.EvaluateAsync(Banner)).Contains("view=true " + Said).Because("the folder buttons stand further down than the top of the page");

            rig.Host.Opens = true;
            _ = await page.EvaluateAsync(Press);

            await page.ShowsAsync(Banner, "banner=hidden", patience: TestDefaults.InProcessHang);
            await Assert.That(await WaitForAsync(() => rig.Host.Opened.Count is 2)).IsTrue();
        });
    }

    /// <summary>The desktop of the next test shows a folder as asked for only once it has that folder's own answer.</summary>
    [Test]
    public async Task ARecordedFolderHasItsAnswerBeforeATestCanSeeIt()
    {
        var host = new RecordingHost();
        var shown = -1;

        host.Answers = () =>
        {
            shown = host.Opened.Count;
            return Task.FromResult(false);
        };

        await Assert.That(await host.OpenFolderAsync("a folder")).IsFalse();
        await Assert.That(shown).IsEqualTo(0);
        await Assert.That(host.Opened.Count).IsEqualTo(1);
    }

    /// <summary>
    /// Two presses can be answered the wrong way round, because Windows takes its own time over each folder, and one can
    /// get no answer at all. The page keeps what it says about the later one, and what it says last of all. When the later
    /// one worked it says nothing about that, and the folder of the first that did not open is still told.
    /// </summary>
    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task InARealBrowserALateAnswerTakesTheWordsOfNoLaterOneAway(string browser)
    {
        const string Banner = "() => 'banner=' + (document.getElementById('banner').hidden ? 'hidden' : document.getElementById('banner').textContent)";
        const string Goodbye = "BrowserAI is closing, and the suite says so.";

        static string press(string folder) => $"() => {{ document.getElementById('b-open-folder-{folder}').click(); return 'pressed'; }}";
        static string answered(string folder) => $"() => 'answered=' + !document.getElementById('b-open-folder-{folder}').disabled";

        await InABrowserAsync(browser, async (rig, client, session, page) =>
        {
            var lost = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var data = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var logs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var late = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var opened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var again = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var answers = new Queue<TaskCompletionSource<bool>>([lost, data, logs, late, opened, again]);

            rig.Host.Answers = () => answers.Dequeue().Task;

            await page.NavigateAsync(await rig.HandOutAsync());

            await page.ConnectsAsync(rig);

            // The states a tab gets as it connects come before the presses.
            rig.Clock.Advance(BrowserAI.Page.PageService.HoldsWatchPeriod);

            // The first press can be cut off here while BrowserAI still has it.
            _ = await page.EvaluateAsync("() => { const real = fetch; window.fetch = (...request) => { window.fetch = real; return Promise.race([real(...request), new Promise((_, lose) => { window.lose = lose; })]); }; return 'wrapped'; }");
            _ = await page.EvaluateAsync(press("install"));
            await Assert.That(await WaitForAsync(() => rig.Host.Opened.Count is 1)).IsTrue();
            _ = await page.EvaluateAsync(press("data"));
            await Assert.That(await WaitForAsync(() => rig.Host.Opened.Count is 2)).IsTrue();
            _ = await page.EvaluateAsync(press("logs"));
            await Assert.That(await WaitForAsync(() => rig.Host.Opened.Count is 3)).IsTrue();

            logs.SetResult(false);
            await isAnsweredAsync("logs");

            var said = await page.EvaluateAsync(Banner);

            await Assert.That(said).Contains("Windows did not open the folder ");

            data.SetResult(false);
            await isAnsweredAsync("data");
            await Assert.That(await page.EvaluateAsync(Banner)).IsEqualTo(said).Because("the first press was answered after the second");

            _ = await page.EvaluateAsync("() => { lose(new TypeError('the suite cut this request off')); return 'lost'; }");
            await isAnsweredAsync("install");
            await Assert.That(await page.EvaluateAsync(Banner)).IsEqualTo(said).Because("a press before that one got no answer");
            lost.SetResult(false);

            _ = await page.EvaluateAsync(press("data"));
            await Assert.That(await WaitForAsync(() => rig.Host.Opened.Count is 4)).IsTrue();
            _ = await page.EvaluateAsync(press("logs"));
            await Assert.That(await WaitForAsync(() => rig.Host.Opened.Count is 5)).IsTrue();
            opened.SetResult(true);
            await isAnsweredAsync("logs");
            await Assert.That(await page.EvaluateAsync(Banner)).Contains("banner=hidden");
            late.SetResult(false);
            await isAnsweredAsync("data");
            await Assert.That(await page.EvaluateAsync(Banner)).Contains("Windows did not open the folder ").And.Contains("data. Check whether it is still there.");

            // The page's last word is its last.
            _ = await page.EvaluateAsync(press("data"));
            await Assert.That(await WaitForAsync(() => rig.Host.Opened.Count is 6)).IsTrue();
            rig.Page.Tell(Goodbye);
            await page.ShowsAsync(Banner, Goodbye);
            again.SetResult(false);
            await isAnsweredAsync("data");
            await Assert.That(await page.EvaluateAsync(Banner)).Contains(Goodbye);

            async Task isAnsweredAsync(string folder) =>
                await page.ShowsAsync(answered(folder), "answered=true");
        });
    }

    /// <summary>
    /// Runs a test against a page of its own in a hidden browser of its own, and ends the browser's session
    /// after it.
    /// </summary>
    private static async Task InABrowserAsync(
        string browser,
        Func<PageRig, RawStdioClient, string, PageInABrowser, Task> act,
        ChangelogSection? changelog = null,
        Func<PageFacts, PageFacts>? facts = null)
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

        await using var rig = await PageRig.CreateAsync(changelog: changelog, facts: facts);
        using var scratch = await ScratchDirectory.CreateAsync($"page-tabs-{browser}");

        var session = Path.Combine(scratch.Path, "page-session");

        await using var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, PublishedSlice.Mcp, scratch.Path, PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var page = await PageInABrowser.OpenAsync(client, session, browser, "the suite opening BrowserAI's own page in a headless browser");

        try
        {
            await act(rig, client, session, page);
        }
        finally
        {
            await page.EndAsync();
        }
    }

    /// <summary>
    /// In a real browser the conversations page draws a line for each conversation and each session, a
    /// click on a card shows what it is beside the map, and a new state keeps the keyboard focus and the
    /// choice.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A new state replaces the page's main part, the focused element with it, so the page's script has to
    /// put the focus back.
    /// </para>
    /// <para>
    /// The new state is told from the old by a mark that the test sets on the old main part, which a
    /// replacement takes away.
    /// </para>
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task InARealBrowserTheMapDrawsItsLinesAndANewStateKeepsTheFocusAndTheChoice(string browser)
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

        await using var rig = await PageRig.CreateAsync();
        using var scratch = await ScratchDirectory.CreateAsync($"page-map-{browser}");

        rig.Sessions.Snapshot = PageBoardTests.Busy();

        var address = await rig.HandOutAsync(PageKind.Sessions);
        var session = Path.Combine(scratch.Path, "map-session");
        var node = "n-s-" + BrowserAI.Page.OpaqueId.Of(PageBoardTests.CheckoutRounding);

        await using var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, PublishedSlice.Mcp, scratch.Path, PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var page = await PageInABrowser.OpenAsync(client, session, browser, "the suite opening BrowserAI's own map in a headless browser");

        try
        {
            // A window wide enough for the map. A narrower one shows a list.
            await page.ResizeAsync(1440, 900);

            await page.NavigateAsync(address);

            await page.ConnectsAsync(rig);

            // One line from each conversation to BrowserAI, and one on from it to each session and to a
            // conversation's "No browser yet": three conversations, three sessions, one kept, and one with no
            // browser.
            await page.ShowsAsync("() => 'wires=' + document.querySelectorAll('#wires path.wire').length", "wires=7");

            // A click on a session's card shows what it is, and the card keeps the focus.
            _ = await page.EvaluateAsync($"() => {{ const card = document.getElementById('{node}'); card.focus(); card.click(); return 'clicked'; }}");

            await Assert.That(await page.EvaluateAsync($"() => 'shown=' + !document.getElementById('inspect-{node[2..]}').hidden")).Contains("shown=true");
            await Assert.That(await page.EvaluateAsync($"() => 'pressed=' + document.getElementById('{node}').getAttribute('aria-pressed')")).Contains("pressed=true");

            // A new state: the session's browser closes.
            _ = await page.EvaluateAsync("() => { document.querySelector('#main > *').dataset.old = 'yes'; return 'marked'; }");

            rig.Sessions.Snapshot = PageBoardTests.Busy(checkoutOpen: false);
            rig.Clock.Advance(BrowserAI.Page.PageService.HoldsWatchPeriod);

            // Waits for the closed view itself and not only for the mark to go. The page's first draw starts a
            // folder measurement on the thread pool, which sends a state of its own when it is in: it can take the
            // mark away with the browser still drawn open.
            //
            // browser_evaluate answers "### Result" and the value in quotes, so the value is looked for inside the
            // answer.
            await page.ShowsAsync(
                $"() => (document.querySelector('[data-old]') ? 'mark=kept' : 'mark=gone') + ' ' + document.getElementById('inspect-{node[2..]}').textContent",
                static drawn => drawn.Contains("mark=gone", StringComparison.Ordinal) && drawn.Contains("No browser open", StringComparison.Ordinal),
                "the page draws the session with its browser closed");

            await Assert.That(await page.EvaluateAsync("() => 'focus=' + (document.activeElement ? document.activeElement.id : '')")).Contains($"focus={node}");
            await Assert.That(await page.EvaluateAsync($"() => 'shown=' + !document.getElementById('inspect-{node[2..]}').hidden")).Contains("shown=true");
            await Assert.That(await page.EvaluateAsync("() => 'wires=' + document.querySelectorAll('#wires path.wire').length")).Contains("wires=7");
        }
        finally
        {
            await page.EndAsync();
        }
    }

    /// <summary>
    /// In a real browser a button that is pressed on one state and let go after the next still does what it
    /// says, and the inspector stays where it was scrolled to.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A new state replaces the page's main part, and while agents work one comes every second or so. Drawn
    /// under a held mouse it takes the button away, and the browser gives the click to what the two
    /// elements have in common, which is no button. So the script draws nothing while a button is held. It
    /// puts the inspector's scroll position back as well.
    /// </para>
    /// <para>
    /// The mouse is the browser's own, moved, pressed and let go through the tools, because a click made by
    /// a script has no press to lose. A state sent while the button is held is known to have arrived by the
    /// figures sent after it, which are drawn at once.
    /// </para>
    /// <para>
    /// A finger's click comes in a task of its own, after the finger is gone, so a state that waited has to
    /// wait a moment longer.
    /// </para>
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task InARealBrowserAPressOutlivesANewStateAndTheInspectorStaysWhereItWasScrolled(string browser)
    {
        const long MiB = 1024 * 1024;

        await SuiteEnvironment.RequirePublishedSliceAsync();

        if (browser is ProvisionedBrowsers.Firefox)
        {
            await SuiteEnvironment.RequireProvisionedFirefoxAsync();
        }
        else
        {
            await SuiteEnvironment.RequireProvisionedChromiumAsync();
        }

        await using var rig = await PageRig.CreateAsync();
        using var scratch = await ScratchDirectory.CreateAsync($"page-press-{browser}");

        var checkout = BrowserAI.Page.OpaqueId.Of(PageBoardTests.CheckoutRounding);
        var button = "ib-open-session-" + checkout;

        rig.Sessions.Snapshot = PageBoardTests.Busy();
        rig.Usage.Reading = new UsageReading(new ProcessCounters(0, 46 * MiB, 30 * MiB), [], [new SessionReading(checkout, 0, 400 * MiB, 100 * MiB, 141 * MiB)], 4);

        var address = await rig.HandOutAsync(PageKind.Sessions);
        var session = Path.Combine(scratch.Path, "press-session");

        await using var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, PublishedSlice.Mcp, scratch.Path, PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var page = await PageInABrowser.OpenAsync(client, session, browser, "the suite pressing a button of BrowserAI's own page in a headless browser");

        try
        {
            // Wide enough for the map, and low enough that the inspector has to be scrolled.
            await page.ResizeAsync(1440, 420);

            await page.NavigateAsync(address);

            await page.ConnectsAsync(rig);
            await page.ShowsAsync("() => 'wires=' + document.querySelectorAll('#wires path.wire').length", "wires=7");

            // The first seconds of the watch are over before anything is pressed: what they find new, and the
            // measurement they start, send states of their own.
            rig.Clock.Advance(BrowserAI.Page.PageService.HoldsWatchPeriod);
            await Assert.That(await WaitForAsync(() => rig.Folders.Measured >= 2)).IsTrue();

            // The button at the foot of the inspector, scrolled into sight, and where it stands.
            var read = await page.EvaluateAsync(
                $"() => {{ document.getElementById('n-s-{checkout}').click(); const box = document.getElementById('inspector'); const pressed = document.getElementById('{button}'); pressed.scrollIntoView({{ block: 'center' }});"
                + " const at = pressed.getBoundingClientRect(); window.clicked = 'nothing yet';"
                + " document.addEventListener('click', (event) => { const hit = event.target.closest('button'); window.clicked = hit ? hit.id : 'no button'; }, true);"
                + " document.querySelector('#main > *').dataset.old = 'yes';"
                + " return 'x=' + Math.round(at.left + at.width / 2) + ' y=' + Math.round(at.top + at.height / 2) + ' scrolled=' + Math.round(box.scrollTop); }");

            await Assert.That(MeasureOf(read, "scrolled")).IsGreaterThan(0).Because("an inspector that is not scrolled would stay where it is by itself: " + read);

            await page.DoAsync("browser_mouse_move_xy", new JsonObject { ["x"] = MeasureOf(read, "x"), ["y"] = MeasureOf(read, "y") });
            await page.DoAsync("browser_mouse_down", []);

            // Held: the session's browser closes, and figures read after that follow it.
            rig.Sessions.Snapshot = PageBoardTests.Busy(checkoutOpen: false);
            rig.Clock.Advance(BrowserAI.Page.PageService.HoldsWatchPeriod);
            rig.Usage.Reading = new UsageReading(new ProcessCounters(0, 46 * MiB, 30 * MiB), [], [new SessionReading(checkout, 0, 700 * MiB, 77 * MiB, 141 * MiB)], 4);
            rig.Clock.Advance(BrowserAI.Page.PageService.UsageInterval);

            await page.ShowsAsync($"() => 'own=' + document.querySelector('[data-usage=\"{UsageContent.SessionKey(checkout, "own")}\"]').textContent", "own=777 MB");

            await page.DoAsync("browser_mouse_up", []);

            await Assert.That(await page.EvaluateAsync("() => 'clicked=' + window.clicked")).Contains("clicked=" + button);
            await Assert.That(await WaitForAsync(() => rig.Host.Opened.Contains(PageBoardTests.CheckoutRounding))).IsTrue();

            // Let go: the state that waited is drawn, and the inspector is where it was.
            await page.ShowsAsync(
                $"() => (document.querySelector('[data-old]') ? 'mark=kept' : 'mark=gone') + ' ' + document.getElementById('inspect-s-{checkout}').textContent",
                static drawn => drawn.Contains("mark=gone", StringComparison.Ordinal) && drawn.Contains("No browser open", StringComparison.Ordinal),
                "the page draws the session with its browser closed");

            var after = await page.EvaluateAsync("() => { const box = document.getElementById('inspector'); return 'scrolled=' + Math.round(box.scrollTop) + ' end=' + Math.round(box.scrollHeight - box.clientHeight); }");

            // The panel says other words now, so its foot can be a line higher than it was, and a browser may
            // stand half a pixel off either.
            await Assert.That(Math.Abs(MeasureOf(after, "scrolled") - Math.Min(MeasureOf(read, "scrolled"), MeasureOf(after, "end")))).IsLessThanOrEqualTo(1).Because($"{read}, and after it {after}");

            // A finger. The two events are the script's own, because no tool here presses with one. What is tested
            // is the click between them and the state.
            static string finger(string name, int buttons) =>
                $"window.finger.dispatchEvent(new PointerEvent('{name}', {{ bubbles: true, button: 0, buttons: {buttons}, pointerType: 'touch' }}));";

            Task<string> pressWithAFingerAsync() => page.EvaluateAsync(
                $"() => {{ document.querySelector('#main > *').dataset.old = 'yes'; window.finger = document.getElementById('{button}'); window.clicked = 'nothing yet'; {finger("pointerdown", 1)} return 'pressed'; }}");

            async Task stateArrivesAsync(bool checkoutOpen, int own)
            {
                rig.Sessions.Snapshot = PageBoardTests.Busy(checkoutOpen);
                rig.Clock.Advance(BrowserAI.Page.PageService.HoldsWatchPeriod);
                rig.Usage.Reading = new UsageReading(new ProcessCounters(0, 46 * MiB, 30 * MiB), [], [new SessionReading(checkout, 0, 700 * MiB, own * MiB, 141 * MiB)], 4);
                rig.Clock.Advance(BrowserAI.Page.PageService.UsageInterval);

                await page.ShowsAsync($"() => 'own=' + document.querySelector('[data-usage=\"{UsageContent.SessionKey(checkout, "own")}\"]').textContent", $"own={700 + own} MB");
            }

            Task stateIsDrawnAsync() => page.ShowsAsync("() => document.querySelector('[data-old]') ? 'mark=kept' : 'mark=gone'", "mark=gone");

            _ = await pressWithAFingerAsync();
            await stateArrivesAsync(checkoutOpen: true, own: 78);

            // The click comes in a task of its own, a moment after the finger is gone.
            await Assert.That(await page.EvaluateAsync(
                $"async () => {{ {finger("pointerup", 0)} await new Promise((later) => setTimeout(later, 50)); const kept = window.finger.isConnected; window.finger.click(); return 'kept=' + kept + ' clicked=' + window.clicked; }}"))
                .Contains("kept=true clicked=" + button);
            await Assert.That(await WaitForAsync(() => rig.Host.Opened.Count is 2)).IsTrue();
            await stateIsDrawnAsync();

            // A finger that made no click holds the page back no longer than one can take.
            _ = await pressWithAFingerAsync();
            await stateArrivesAsync(checkoutOpen: false, own: 79);
            _ = await page.EvaluateAsync($"() => {{ {finger("pointerup", 0)} return 'let go'; }}");
            await stateIsDrawnAsync();

            // A reading without the session: it runs nothing any more, and its last figures go.
            rig.Usage.Reading = new UsageReading(new ProcessCounters(0, 46 * MiB, 30 * MiB), [], [], 4);
            rig.Clock.Advance(BrowserAI.Page.PageService.UsageInterval);

            await page.ShowsAsync($"() => 'own=' + document.querySelector('[data-usage=\"{UsageContent.SessionKey(checkout, "own")}\"]').textContent", "own=Not running", because: "a session that the last reading does not have uses nothing any more", patience: TestDefaults.InProcessHang);
        }
        finally
        {
            await page.EndAsync();
        }
    }

    /// <summary>
    /// In a real browser a new state leaves the page as it stands where only the ends of its countdowns
    /// have moved, and text a person has selected stays selected over one that says something new.
    /// </summary>
    /// <remarks>
    /// While a call runs, its session's countdown starts again every second. With an update waiting the
    /// update page would be replaced once a second, and what a person had selected in it, to copy a folder
    /// or a version, would be gone each time.
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task InARealBrowserASelectionOutlivesANewStateAndAMovedCountdownDrawsNothing(string browser)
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

        // A hidden browser that reads the release notes and closes at a moment, and others after it.
        static UpdateHoldSnapshot held(DateTimeOffset closes, params string[] purposes) =>
            new(DateTimeOffset.UnixEpoch, UpdateHoldState.Held, "9.9.9", [.. purposes.Select((purpose, index) => new HoldingSession($@"C:\work\hidden-{index}", purpose, closes))], [], []);

        const string Notes = "Reads the release notes";

        var closes = DateTimeOffset.UnixEpoch.AddMinutes(50);
        var holds = new SetHolds { Snapshot = held(closes, Notes) };

        await using var rig = await PageRig.CreateAsync(holds: holds);
        using var scratch = await ScratchDirectory.CreateAsync($"page-selection-{browser}");

        // The first measurement of the folders sends every tab a state of its own, at a moment that nothing here
        // waits for, and the page is drawn again with it. So there is none.
        rig.Folders.Hold = new TaskCompletionSource();

        var address = await rig.HandOutAsync(PageKind.Update);
        var session = Path.Combine(scratch.Path, "selection-session");

        await using var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, PublishedSlice.Mcp, scratch.Path, PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var page = await PageInABrowser.OpenAsync(client, session, browser, "the suite selecting text on BrowserAI's own page in a headless browser");

        try
        {
            Task<string> stateOfThePageAsync() => page.EvaluateAsync(
                "() => (document.querySelector('[data-old]') ? 'mark=kept' : 'mark=gone') + ' selected=<' + getSelection().toString() + '>'");

            async Task shownAsync(UpdateHoldSnapshot snapshot, string condition)
            {
                holds.Snapshot = snapshot;
                rig.Clock.Advance(BrowserAI.Page.PageService.HoldsWatchPeriod);
                await page.ShowsAsync($"() => 'there=' + ({condition})", "there=true");
            }

            static string endsAt(DateTimeOffset moment) =>
                $"document.querySelector('#hidden [data-ends-at]').dataset.endsAt === '{moment.ToUnixTimeMilliseconds()}'";

            await page.NavigateAsync(address);

            await page.ConnectsAsync(rig);

            // A minute on, the states a tab is sent as it connects are behind it.
            closes += TimeSpan.FromMinutes(1);
            await shownAsync(held(closes, Notes), endsAt(closes));

            _ = await page.EvaluateAsync(
                "() => { document.querySelector('#main > *').dataset.old = 'yes';"
                + $" const words = [...document.querySelectorAll('#hidden .sub')].find((line) => line.textContent === '{Notes}').firstChild;"
                + " getSelection().setBaseAndExtent(words, 'Reads '.length, words, 'Reads the release'.length); return 'selected'; }");
            await Assert.That(await stateOfThePageAsync()).Contains("mark=kept selected=<the release>");

            // A call runs: its session closes a second later than it did, within the same minute.
            for (var second = 0; second < 3; second++)
            {
                closes += TimeSpan.FromSeconds(1);
                await shownAsync(held(closes, Notes), endsAt(closes));
            }

            await Assert.That(await stateOfThePageAsync()).Contains("mark=kept selected=<the release>");

            // Another session opens, which is something new to say.
            await shownAsync(held(closes, Notes, "Fills in the order form"), "document.getElementById('hidden').textContent.includes('Fills in the order form')");
            await Assert.That(await stateOfThePageAsync()).Contains("mark=gone selected=<the release>");

            // Where the words are no longer there, nothing else is selected in their place.
            await shownAsync(held(closes, "Fills in the order form"), $"!document.getElementById('hidden').textContent.includes('{Notes}')");
            await Assert.That(await stateOfThePageAsync()).Contains("selected=<>");
        }
        finally
        {
            await page.EndAsync();
        }
    }

    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task InARealBrowserTheFolderButtonsAreLinksAndTheFirstCarriesTheLineAboutTheBrowsersQuestion(string browser)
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

        await using var rig = await PageRig.CreateAsync(registration: new FakeRegistration { State = PageBoardTests.Apps() }, facts: facts => facts with { LinkScheme = "browserai-test" });
        using var scratch = await ScratchDirectory.CreateAsync($"page-links-{browser}");

        var address = await rig.HandOutAsync();
        var session = Path.Combine(scratch.Path, "links-session");

        await using var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, PublishedSlice.Mcp, scratch.Path, PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var page = await PageInABrowser.OpenAsync(client, session, browser, "the suite reading BrowserAI's own folder links in a headless browser");

        try
        {
            await page.NavigateAsync(address);

            await page.ConnectsAsync(rig);

            await Assert.That(await page.EvaluateAsync("() => 'links=' + document.querySelectorAll('a[data-link=\"open-folder\"]').length")).Contains("links=3");
            await Assert.That(await page.EvaluateAsync("() => document.querySelector('a[data-link]').getAttribute('href')"))
                .Contains($"browserai-test:open-folder?folder=install&t={rig.Gate.Token}");

            // The script's one line, under the row that holds the first link, and only one.
            await page.ShowsAsync("() => 'hints=' + document.querySelectorAll('.link-hint').length", "hints=1");
            await Assert.That(await page.EvaluateAsync("() => document.querySelector('.link-hint').textContent")).Contains(PageContent.LinkHint);
            await Assert.That(await page.EvaluateAsync("() => 'under=' + (document.querySelector('a[data-link]').closest('.btn-row').nextElementSibling === document.querySelector('.link-hint'))"))
                .Contains("under=true");
        }
        finally
        {
            await page.EndAsync();
        }
    }

    /// <summary>
    /// In a real browser every line of the map says its state in a word, a conversation's half of its line
    /// carries a strand for each state its sessions have, and the legend draws a sample of each line. An
    /// address that names a session opens with it chosen and a new state keeps it, the inspector points at
    /// the card chosen, and the arrow keys move between cards.
    /// </summary>
    /// <remarks>
    /// The markup is held by <see cref="ConversationsMapTests"/>.
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task InARealBrowserEachLineNamesItsStateAndAConversationsHalfCarriesEveryStateOfItsSessions(string browser)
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

        await using var rig = await PageRig.CreateAsync();
        using var scratch = await ScratchDirectory.CreateAsync($"page-lines-{browser}");

        rig.Sessions.Snapshot = ConversationsMapTests.Mixed();

        var address = await rig.HandOutAsync(PageKind.Sessions);
        var session = Path.Combine(scratch.Path, "lines-session");
        var pricing = BrowserAI.Page.OpaqueId.Of(ConversationsMapTests.Pricing);

        await using var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, PublishedSlice.Mcp, scratch.Path, PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var page = await PageInABrowser.OpenAsync(client, session, browser, "the suite reading the lines of BrowserAI's own map in a headless browser");

        try
        {
            Task pressAsync(string key) => page.DoAsync("browser_press_key", new JsonObject { ["key"] = key });

            async Task openAsync(string url)
            {
                await page.NavigateAsync(url);

                await page.ConnectsAsync(rig);
            }

            await page.ResizeAsync(1440, 900);

            await openAsync(address);

            // The script draws the lines in one go, labels and all, so once there is one line the count is read at
            // once and not waited for. Five lines on from BrowserAI, each named: a closed browser, a window and a
            // hidden one for the first conversation, the second's "No browser yet", and the kept session.
            await page.ShowsAsync("() => 'wires=' + document.querySelectorAll('#wires path.wire').length", static answer => answer.Contains("wires=", StringComparison.Ordinal) && !answer.Contains("wires=0", StringComparison.Ordinal), "the page draws lines");
            await Assert.That(await page.EvaluateAsync("() => 'labels=' + document.querySelectorAll('#wires .lab').length")).Contains("labels=5");
            await Assert.That(await page.EvaluateAsync("() => [...document.querySelectorAll('#wires .lab text')].map((text) => text.textContent).sort().join('|')"))
                .Contains("Hidden|Kept|No browser|No browser|On screen");

            // The first conversation's half carries one strand for each of its three states.
            await Assert.That(await page.EvaluateAsync("() => 'strands=' + document.querySelectorAll('#wires .route[data-part=\"left\"][data-row=\"c-401-0\"] path.wire').length")).Contains("strands=3");
            await Assert.That(await page.EvaluateAsync("() => [...document.querySelectorAll('#wires .route[data-part=\"left\"][data-row=\"c-401-0\"] path.wire')].map((wire) => wire.getAttribute('class')).join('|')"))
                .Contains("wire w|wire h|wire c");
            await Assert.That(await page.EvaluateAsync("() => 'wires=' + document.querySelectorAll('#wires path.wire').length")).Contains("wires=9");

            // The legend draws a sample of each of the four lines, with its word.
            await Assert.That(await page.EvaluateAsync("() => [...document.querySelectorAll('.legend-row svg.sample')].map((box) => box.dataset.sample + ':' + box.querySelectorAll('path.wire').length + ':' + box.querySelectorAll('.lab').length).join('|')"))
                .Contains("w:1:1|h:1:1|c:1:1|k:1:1");

            // A card chosen: the inspector points at it.
            _ = await page.EvaluateAsync("() => { document.getElementById('n-c-401-0').click(); return 'clicked'; }");

            await Assert.That(await page.EvaluateAsync("() => 'pointing=' + document.getElementById('inspector').classList.contains('pointing')")).Contains("pointing=true");

            // The arrow keys move between cards: right from a conversation is BrowserAI, and right again a session
            // of that conversation's row.
            _ = await page.EvaluateAsync("() => { document.getElementById('n-c-401-0').focus(); return 'focused'; }");
            await pressAsync("ArrowRight");

            await Assert.That(await page.EvaluateAsync("() => 'focus=' + (document.activeElement ? document.activeElement.id : '')")).Contains("focus=n-hub");

            await pressAsync("ArrowRight");

            await Assert.That(await page.EvaluateAsync("() => 'focus=' + (document.activeElement ? document.activeElement.id : '')")).Contains("focus=n-s-");

            // An address that names a session opens with that session chosen, and a new state keeps it. The page's
            // script has run by the time the navigation returns.
            await openAsync(address + "&id=" + pricing);

            await Assert.That(await page.EvaluateAsync($"() => 'shown=' + !document.getElementById('inspect-s-{pricing}').hidden + ',pressed=' + document.getElementById('n-s-{pricing}').getAttribute('aria-pressed')"))
                .Contains("shown=true,pressed=true");

            _ = await page.EvaluateAsync("() => { document.querySelector('#main > *').dataset.old = 'yes'; return 'marked'; }");

            rig.Sessions.Snapshot = ConversationsMapTests.Mixed(historyOpen: true);
            rig.Clock.Advance(BrowserAI.Page.PageService.HoldsWatchPeriod);

            await page.ShowsAsync("() => document.querySelector('[data-old]') ? 'old' : 'replaced'", "replaced");
            await Assert.That(await page.EvaluateAsync($"() => 'shown=' + !document.getElementById('inspect-s-{pricing}').hidden + ',pressed=' + document.getElementById('n-s-{pricing}').getAttribute('aria-pressed')"))
                .Contains("shown=true,pressed=true");
        }
        finally
        {
            await page.EndAsync();
        }
    }

    /// <summary>
    /// In a real browser the map of forty rows is taller than one of three and no wider, with every line
    /// drawn and named and each row's two cards on one row. Nothing on the page is wider than the window.
    /// BrowserAI's column runs beside every row and a click in it chooses BrowserAI, and at the last row
    /// BrowserAI's card and the inspector are both in view. A step right into BrowserAI's column and a step
    /// right again land on the row the first step came from.
    /// </summary>
    /// <remarks>
    /// The forty rows arrive as the next state of a tab drawn with three, so both measurements are of one
    /// tab at one window size.
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task InARealBrowserAMapOfManyRowsGrowsInHeightOnlyAndKeepsBrowserAIAndTheInspectorInView(string browser)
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

        await using var rig = await PageRig.CreateAsync();
        using var scratch = await ScratchDirectory.CreateAsync($"page-tall-{browser}");

        var forty = ConversationsMapTests.Rows(40);
        var board = PageBoard.Of(forty);
        var strands = board.Conversations.Sum(conversation => ConversationsContent.StrandsOf(conversation).Split(' ').Length);
        var named = board.Conversations.Sum(conversation => Math.Max(1, conversation.Sessions.Count)) + board.Unlinked.Count;
        var last = board.Conversations.Last(conversation => conversation.Sessions.Count > 0);
        var middle = board.Conversations.Skip(board.Conversations.Count / 2).First(conversation => conversation.Sessions.Count > 0);
        var lastHeld = board.All[^1].Id;

        rig.Sessions.Snapshot = ConversationsMapTests.Rows(3);

        var address = await rig.HandOutAsync(PageKind.Sessions);
        var session = Path.Combine(scratch.Path, "tall-session");

        await using var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, PublishedSlice.Mcp, scratch.Path, PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var page = await PageInABrowser.OpenAsync(client, session, browser, "the suite reading BrowserAI's own map of forty rows in a headless browser");

        try
        {
            Task pressAsync(string key) => page.DoAsync("browser_press_key", new JsonObject { ["key"] = key });

            await page.ResizeAsync(1440, 900);

            await page.NavigateAsync(address);

            await page.ConnectsAsync(rig);
            await page.ShowsAsync("() => 'wires=' + document.querySelectorAll('#wires path.wire').length", static answer => answer.Contains("wires=", StringComparison.Ordinal) && !answer.Contains("wires=0", StringComparison.Ordinal), "the page draws lines");

            // Three rows: the map's width and height, and a map that fits the window.
            var atThree = await page.EvaluateAsync(MapMeasure);

            await Assert.That(atThree).Contains("map=grid list=none tall=false");

            // Forty rows, as the tab's next state.
            _ = await page.EvaluateAsync("() => { document.querySelector('#main > *').dataset.old = 'yes'; return 'marked'; }");

            rig.Sessions.Snapshot = forty;
            rig.Clock.Advance(BrowserAI.Page.PageService.HoldsWatchPeriod);

            // Waits for the forty rows' own state and not for the first one to take the mark away: the folder
            // measurement that the first draw started sends a state of its own when it is in. The state is told by
            // its last session, which the map and the list both name, so a page that draws no map fails below and
            // not by running out of time here.
            await page.ShowsAsync($"() => (document.querySelector('[data-old]') ? 'mark=kept' : 'mark=gone') + ' forty=' + document.getElementById('main').innerHTML.includes('{lastHeld}')", "mark=gone forty=true");
            await Assert.That(await page.EvaluateAsync("() => 'rows=' + document.querySelectorAll('.map-rows > .left').length + '.'")).Contains("rows=40.");

            // A strand for each state of each conversation, a line on from BrowserAI to each session and to each
            // "No browser yet", and a word on each of those.
            await Assert.That(await page.EvaluateAsync("() => 'wires=' + document.querySelectorAll('#wires path.wire').length")).Contains($"wires={strands + named}");
            await Assert.That(await page.EvaluateAsync("() => 'labels=' + document.querySelectorAll('#wires .lab').length")).Contains($"labels={named}");

            // Still the map, no wider than at three rows and taller, and no page wider than the window.
            var atForty = await page.EvaluateAsync(MapMeasure);

            await Assert.That(atForty).Contains("map=grid list=none tall=true");
            await Assert.That(atForty).Contains("wider=false");
            await Assert.That(atThree).Contains("wider=false");
            await Assert.That(MeasureOf(atForty, "width")).IsLessThanOrEqualTo(MeasureOf(atThree, "width"));
            await Assert.That(MeasureOf(atForty, "height")).IsGreaterThan(MeasureOf(atThree, "height"));

            // Each row's two cards on one row, the rows down the page in order, and BrowserAI's column beside
            // every one of them.
            await Assert.That(await page.EvaluateAsync(MapRows)).Contains("rows=40 misplaced=0 column=every");

            // A click on BrowserAI's column far below its card chooses BrowserAI.
            _ = await page.EvaluateAsync("() => { document.querySelector('.hub-cell').click(); return 'clicked'; }");

            await Assert.That(await page.EvaluateAsync("() => 'shown=' + !document.getElementById('inspect-hub').hidden + ',pressed=' + document.getElementById('n-hub').getAttribute('aria-pressed')"))
                .Contains("shown=true,pressed=true");

            // The page scrolled to its last row, and a session chosen of the last conversation that has one.
            _ = await page.EvaluateAsync("() => { const rows = document.querySelectorAll('.map-rows > .right'); rows[rows.length - 1].scrollIntoView({ block: 'end' }); return 'scrolled'; }");
            _ = await page.EvaluateAsync($"() => {{ document.querySelector('.right[data-row=\"{last.Key}\"] .node').click(); return 'clicked'; }}");

            await Assert.That(await page.EvaluateAsync(InView)).Contains("scrolled=true hub=in inspector=in pointing=true");

            // Right into BrowserAI's column from a conversation at the bottom of the window, far below BrowserAI's
            // own card at its top, and right again: one of that conversation's sessions, and not the row nearest
            // the card.
            _ = await page.EvaluateAsync($"() => {{ const card = document.getElementById('n-{middle.Key}'); card.scrollIntoView({{ block: 'end' }}); card.focus({{ preventScroll: true }}); return 'focused'; }}");
            await pressAsync("ArrowRight");

            await Assert.That(await page.EvaluateAsync("() => 'focus=' + (document.activeElement ? document.activeElement.id : '')")).Contains("focus=n-hub");

            await pressAsync("ArrowRight");

            await Assert.That(await page.EvaluateAsync("() => { const cell = document.activeElement ? document.activeElement.closest('[data-row]') : null; return 'row=' + (cell ? cell.dataset.row : '') + '.'; }"))
                .Contains($"row={middle.Key}.");
        }
        finally
        {
            await page.EndAsync();
        }
    }

    /// <summary>
    /// The map's width and height, whether the map and the list are shown, whether the script marked the
    /// map tall, and whether anything on the page is wider than the window.
    /// </summary>
    private const string MapMeasure =
        "() => { const map = document.getElementById('map'); const box = map.getBoundingClientRect(); const root = document.documentElement;"
        + " return 'width=' + Math.round(box.width) + ' height=' + Math.round(box.height)"
        + " + ' map=' + getComputedStyle(document.querySelector('.map-layout')).display + ' list=' + getComputedStyle(document.querySelector('.list-view')).display"
        + " + ' tall=' + map.classList.contains('tall') + ' wider=' + (root.scrollWidth > root.clientWidth); }";

    /// <summary>
    /// How many of the map's rows have their two cards off one row or above the row before, and whether
    /// BrowserAI's column runs from the first row's top to the last row's bottom.
    /// </summary>
    private const string MapRows =
        "() => { const lefts = [...document.querySelectorAll('.map-rows > .left')]; const column = document.querySelector('.hub-cell').getBoundingClientRect();"
        + " let misplaced = 0; let bottom = -Infinity;"
        + " for (const left of lefts) { const right = document.querySelector('.map-rows > .right[data-row=\"' + left.dataset.row + '\"]');"
        + " const a = left.getBoundingClientRect(); const b = right.getBoundingClientRect();"
        + " if (Math.abs(a.top + a.height / 2 - (b.top + b.height / 2)) > 1 || Math.min(a.top, b.top) < bottom) { misplaced++; }"
        + " bottom = Math.max(a.bottom, b.bottom); }"
        + " const first = lefts[0].getBoundingClientRect(); const end = lefts[lefts.length - 1].getBoundingClientRect();"
        + " return 'rows=' + lefts.length + ' misplaced=' + misplaced + ' column=' + (column.top <= first.top && column.bottom >= end.bottom ? 'every' : 'short'); }";

    /// <summary>
    /// Whether the page is scrolled more than a window down, BrowserAI's card and the inspector are inside
    /// the window, and the inspector points at the card chosen.
    /// </summary>
    private const string InView =
        "() => { const inside = (element) => { const box = element.getBoundingClientRect(); return box.top >= 0 && box.bottom <= window.innerHeight ? 'in' : 'out'; };"
        + " const inspector = document.getElementById('inspector');"
        + " return 'scrolled=' + (window.scrollY > window.innerHeight) + ' hub=' + inside(document.getElementById('n-hub')) + ' inspector=' + inside(inspector)"
        + " + ' pointing=' + inspector.classList.contains('pointing'); }";

    /// <summary>One number of what <see cref="MapMeasure"/> read.</summary>
    private static int MeasureOf(string measured, string name) =>
        int.Parse(Regex.Match(measured, name + "=(?<value>[0-9]+)").Groups["value"].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// The address a tab shows after the swap: the one it was handed, with the token taken out.
    /// </summary>
    private static string PlainAddressOf(string handed)
    {
        var uri = new Uri(handed);
        var rest = uri.PathAndQuery[(uri.PathAndQuery.IndexOf('/', 1, StringComparison.Ordinal) + 1)..];

        return $"{uri.Scheme}://{uri.Authority}/{rest}";
    }

    /// <summary>The session's tabs, as <c>browser_tabs</c> lists them.</summary>
    private static async Task<string> TabsAsync(RawStdioClient client, string session) =>
        LinesOf(await CallAsync(client, "browser_tabs", new JsonObject
        {
            ["action"] = "list",
            [SessionToolSurface.SessionParameter] = session,
            [SessionToolSurface.WhyParameter] = "the suite reading which tabs are open",
        }));

    /// <summary>Makes one of the session's tabs the one later calls act on.</summary>
    private static async Task SelectAsync(RawStdioClient client, string session, int index)
    {
        var tabs = TextOf(await CallAsync(client, "browser_tabs", new JsonObject
        {
            ["action"] = "select",
            ["index"] = index,
            [SessionToolSurface.SessionParameter] = session,
            [SessionToolSurface.WhyParameter] = "the suite turning to one of BrowserAI's own tabs",
        }));

        // A tab that was not turned to leaves the one before in front, and that one can show what a test looks for too.
        await Assert.That(tabs).Contains($"- {index.ToString(CultureInfo.InvariantCulture)}: (current)");
    }

    /// <summary>The index of the tab a list shows at an address, or <see langword="null"/>.</summary>
    /// <remarks>
    /// Each tab is one line: a dash, its index and a colon, then on one of them <c>(current)</c>, then its
    /// title in square brackets and its address in parentheses.
    /// </remarks>
    private static int? IndexOf(string list, string address)
    {
        foreach (var line in list.Split('\n'))
        {
            var trimmed = line.TrimStart();

            if (trimmed.StartsWith("- ", StringComparison.Ordinal)
                && trimmed.Contains("(" + address + ")", StringComparison.Ordinal)
                && trimmed.IndexOf(':', StringComparison.Ordinal) is > 2 and var colon
                && int.TryParse(trimmed.AsSpan(2, colon - 2), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var index))
            {
                return index;
            }
        }

        return null;
    }

    private static Task<bool> WaitForAsync(
        Func<bool> condition,
        [CallerArgumentExpression(nameof(condition))] string what = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0) =>
        Waits.WaitForAsync(condition, TestDefaults.BrowserHang, what, file, line);

    /// <summary>Waits for a condition for as long as a whole conversation with a browser may take.</summary>
    private static Task<bool> WaitForAsync(
        Func<Task<bool>> condition,
        [CallerArgumentExpression(nameof(condition))] string what = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0) =>
        Waits.WaitForAsync(condition, TestDefaults.BrowserHang, what, file, line);

    /// <summary>What holds the update, as the test sets it.</summary>
    private sealed class SetHolds : IUpdateHolds
    {
        public required UpdateHoldSnapshot Snapshot { get; set; }

        public Task<UpdateHoldSnapshot> ReadAsync() => Task.FromResult(Snapshot);

        public UpdateHoldSnapshot ReadCountdown() => Snapshot;

        public Task<string?> InstallNowAsync(string version, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    }
}
