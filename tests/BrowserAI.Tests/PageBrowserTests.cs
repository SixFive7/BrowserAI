// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Net.WebSockets;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BrowserAI.App;
using BrowserAI.App.Page;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace BrowserAI.Tests;

/// <summary>
/// The page in a real browser, Chromium and Firefox: its script connects, a button
/// posts through the gate, the answer comes back into the page, and a tab a newer
/// one replaced asks to close itself.
/// </summary>
/// <remarks>
/// <para>
/// <b>What raw HTTP cannot show.</b> The gate admits a write only with our exact
/// <c>Origin</c>, <c>Sec-Fetch-Site: same-origin</c> and a JSON content type, and a
/// socket sends whatever it is told to. Whether a real browser's <c>fetch</c> sends
/// exactly that, whether the page's script runs under its own content security
/// policy, and whether <c>window.close()</c> closes the tab it is in are the
/// browser's to answer, in both engines this product provisions.
/// </para>
/// <para>
/// <b>Headless, through BrowserAI's own published server</b>, the way the
/// 2026-10-01 prototype drove its pages through Playwright: the browser is the
/// session's, so nothing reaches the screen, and the page is served from this test
/// host with the update machinery, the servers and the desktop replaced by
/// stand-ins.
/// </para>
/// <para>
/// ⚠️ <b>Whether the replaced tab really goes is the engine's to decide, and the
/// arm holds what the page decides</b>: that its script asks. The HTML standard lets a
/// script close a tab only when a script opened it or its session history holds one
/// document, which a tab the shell opens for a person's start does. A tab the arm can
/// reach is neither in Chromium: measured 2026-10-03, the session's first tab and a
/// new tab given the address both held two entries, the blank page they began on and
/// the page, and Chromium left them open after <c>window.close()</c>, while Firefox
/// closed them. A new blank tab whose one entry a script replaced with the address
/// did not connect at all in either engine within the minute that run waited. So the
/// arm wraps <c>window.close</c> in the old tab before it is replaced, and takes either
/// answer: the tab gone, or the wrapper called.
/// </para>
/// </remarks>
internal sealed class PageBrowserTests
{
    /// <summary>
    /// In a real browser the page connects, a button posts through the gate and its
    /// answer comes back into the page, and the tab asks to close itself once a newer
    /// one has replaced it.
    /// </summary>
    /// <param name="browser">The provisioned family.</param>
    /// <returns>The assertion task.</returns>
    [Test]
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

        PublishedSlice.EnsureFresh();

        await using var rig = await PageRig.CreateAsync();
        using var scratch = await ScratchDirectory.CreateAsync($"page-browser-{browser}");

        // The setup page, where the button the arm clicks is since 2026-10-11 (40 a): the
        // home's cards lead to it, and the registration moved off the home with it.
        var first = await rig.HandOutAsync(PageKind.Setup);
        var session = Path.Combine(scratch.Path, "page-session");

        await using var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, PublishedSlice.Mcp, scratch.Path, PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        _ = await CallAsync(client, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "the suite opening BrowserAI's own page in a headless browser",
            ["browser"] = browser,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        try
        {
            async Task<string> evaluateAsync(string function) =>
                TextOf(await CallAsync(client, "browser_evaluate", new JsonObject
                {
                    ["function"] = function,
                    [SessionToolSurface.SessionParameter] = session,
                    [SessionToolSurface.WhyParameter] = "the suite reading what BrowserAI's own page shows",
                }));

            _ = await CallAsync(client, "browser_navigate", new JsonObject
            {
                ["url"] = first,
                [SessionToolSurface.SessionParameter] = session,
                [SessionToolSurface.WhyParameter] = "the suite opening BrowserAI's own page the way a person's start does",
            });

            // The page's own script opened its stream: the coordinator counts a tab.
            await Assert.That(await WaitForAsync(() => rig.Page.Tabs?.Connected is 1)).IsTrue();
            await Assert.That(await evaluateAsync("() => document.querySelector('.version').textContent")).Contains("9.0.0");
            await Assert.That(await evaluateAsync("() => document.querySelector('h1').textContent")).Contains("Your AI apps");

            // ⚠️ 74 a, 2026-10-12: the engine followed the swap. The address bar holds the
            // plain address, the token is in a cookie no script can read, and the page's
            // stream and its writes went through that cookie.
            await Assert.That(await evaluateAsync("() => 'at=' + location.href")).Contains("at=" + PlainAddressOf(first));
            await Assert.That(await evaluateAsync("() => 'at=' + location.href")).DoesNotContain(rig.Gate.Token);
            await Assert.That(await evaluateAsync("() => 'cookies=' + document.cookie + '.'")).DoesNotContain(rig.Gate.Token);

            // A button, clicked in the page, posts through the gate: the registration,
            // which the rig's first read refused, is read again, and this time it reads.
            // Corrected 2026-10-10 (previously the update check's button, deleted with
            // the page's own update machinery under the maintainer's "9 a").
            var registration = (FakeRegistration)rig.Registration;

            await Assert.That(await WaitForAsync(async () =>
                (await evaluateAsync("() => document.querySelector('button[data-action=\"read-registration\"]') ? 'there' : ''")).Contains("there", StringComparison.Ordinal))).IsTrue();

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

            _ = await evaluateAsync("() => { document.querySelector('button[data-action=\"read-registration\"]').click(); return 'clicked'; }");

            // Until the read arrives, or the page says the gate refused its request,
            // so a refusal fails here at once and not when the hang detector runs out.
            await Assert.That(await WaitForAsync(async () =>
                registration.Reads > reads
                || (await evaluateAsync("() => document.getElementById('banner').hidden ? '' : document.getElementById('banner').textContent"))
                    .Contains("did not take", StringComparison.Ordinal))).IsTrue();
            await Assert.That(registration.Reads).IsGreaterThan(reads);

            // And the answer came back into the page through its stream.
            await Assert.That(await WaitForAsync(async () =>
                (await evaluateAsync("() => document.querySelector('main').textContent")).Contains("Read at", StringComparison.Ordinal))).IsTrue();

            // The old tab's close is wrapped, so that a call to it can be seen in an
            // engine that keeps the tab (see the remarks).
            _ = await evaluateAsync(
                "() => { const close = window.close.bind(window); window.close = () => { document.documentElement.dataset.closeAsked = 'yes'; close(); }; return 'wrapped'; }");

            // A second Start Menu click: a new tab with a new address. The first tab
            // is told it was replaced and asks to close itself.
            var second = await rig.HandOutAsync();

            _ = await CallAsync(client, "browser_tabs", new JsonObject
            {
                ["action"] = "new",
                ["url"] = second,
                [SessionToolSurface.SessionParameter] = session,
                [SessionToolSurface.WhyParameter] = "the suite opening the newer address in a new tab, the way a second Start Menu click does",
            });

            // The old tab is gone, or it is still there and its script asked to close it.
            await Assert.That(await WaitForAsync(async () =>
            {
                var tabs = await TabsAsync(client, session);

                if (IndexOf(tabs, PlainAddressOf(first)) is not { } index)
                {
                    return true;
                }

                await SelectAsync(client, session, index);

                return (await evaluateAsync("() => 'asked=' + (document.documentElement.dataset.closeAsked ?? 'no')")).Contains("asked=yes", StringComparison.Ordinal);
            })).IsTrue();

            await Assert.That(rig.Page.Tabs?.Connected).IsEqualTo(1);

            await SelectAsync(client, session, IndexOf(await TabsAsync(client, session), PlainAddressOf(second))!.Value);
            await Assert.That(await evaluateAsync("() => document.body.dataset.tab")).Contains("2");
        }
        finally
        {
            _ = await CallAsync(client, SessionToolSurface.Destroy, new JsonObject
            {
                ["directory"] = session,
                [SessionToolSurface.WhyParameter] = "the page suite finished with its session",
            });
        }
    }

    /// <summary>
    /// In a real browser eight copies of one tab are connected at once, a button works in every
    /// one of them, what it changes reaches all eight, and a copy that is closed is gone.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-12-28</b>, the maintainer's words of that day, verbatim: <i>"260.7 what lines?
    /// why is ther a limit on six such lines? why not a unique session per tab with unlimiited
    /// tabs?"</i> Two more than the six connections a browser opens to one address, all of which
    /// the tabs' event streams took: the seventh page then waited without end, and so did every
    /// button in the six. A WebSocket is counted apart in both engines.
    /// </para>
    /// <para>
    /// <b>That the page's content security policy lets its own WebSocket through is held here
    /// too</b>, since a tab that could not open one is never connected.
    /// </para>
    /// </remarks>
    /// <param name="browser">The provisioned family.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task InARealBrowserEightCopiesOfOneTabStayConnectedAndAButtonWorksInEach(string browser)
    {
        const int Copies = 8;
        const string ReadAt = "() => 'at=' + (document.querySelector('.read-at')?.firstChild.textContent ?? '')";

        await InABrowserAsync(browser, async (rig, client, session, evaluateAsync) =>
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

            _ = await CallAsync(client, "browser_navigate", new JsonObject
            {
                ["url"] = first,
                [SessionToolSurface.SessionParameter] = session,
                [SessionToolSurface.WhyParameter] = "the suite opening BrowserAI's own page the way a person's start does",
            });

            // A link of the page opened in a new tab is the plain address with the same number.
            for (var copy = 1; copy < Copies; copy++)
            {
                _ = await CallAsync(client, "browser_tabs", new JsonObject
                {
                    ["action"] = "new",
                    ["url"] = PlainAddressOf(first),
                    [SessionToolSurface.SessionParameter] = session,
                    [SessionToolSurface.WhyParameter] = "the suite opening one more copy of BrowserAI's own page",
                });
            }

            await Assert.That(await WaitForAsync(() => rig.Page.Tabs?.Connected is Copies)).IsTrue()
                .Because($"{rig.Page.Tabs?.Connected} of {Copies} copies are connected");

            for (var copy = 0; copy < Copies; copy++)
            {
                await SelectAsync(client, session, copy);

                var reads = registration.Reads;

                // Clicked again while a read is under way, since one asked for then starts none.
                await Assert.That(await WaitForAsync(async () =>
                {
                    _ = await evaluateAsync("() => { document.querySelector('button[data-action=\"read-registration\"]')?.click(); return 'clicked'; }");
                    return registration.Reads > reads;
                })).IsTrue().Because($"the button of copy {copy} asks for a read");

                await Assert.That(await evaluateAsync("() => 'banner=' + (document.getElementById('banner').hidden ? 'hidden' : document.getElementById('banner').textContent)")).Contains("banner=hidden");
            }

            // One more read, at a time of its own, asked for in the last copy and shown in each.
            rig.Clock.Advance(TimeSpan.FromMinutes(5));

            var before = await evaluateAsync(ReadAt);

            await Assert.That(await WaitForAsync(async () =>
            {
                _ = await evaluateAsync("() => { document.querySelector('button[data-action=\"read-registration\"]')?.click(); return 'clicked'; }");
                return await evaluateAsync(ReadAt) != before;
            })).IsTrue();

            var after = await evaluateAsync(ReadAt);

            await Assert.That(after).Contains("at=Read at ");

            for (var copy = 0; copy < Copies; copy++)
            {
                await SelectAsync(client, session, copy);
                await Assert.That(await WaitForAsync(async () => await evaluateAsync(ReadAt) == after)).IsTrue().Because($"copy {copy} is sent what the last one asked for");
            }

            _ = await CallAsync(client, "browser_tabs", new JsonObject
            {
                ["action"] = "close",
                ["index"] = Copies - 1,
                [SessionToolSurface.SessionParameter] = session,
                [SessionToolSurface.WhyParameter] = "the suite closing one copy of BrowserAI's own page",
            });

            await Assert.That(await WaitForAsync(() => rig.Page.Tabs?.Connected is Copies - 1)).IsTrue();
        });
    }

    /// <summary>
    /// In a real browser a tab whose BrowserAI went away without a word says so, keeps asking, and
    /// opens its stream again as soon as something on its address takes it.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-28 with the WebSocket</b>, which a browser does not open again by itself as
    /// it did an event stream: the page's script does, and this holds that it does.
    /// The listener that comes back is a stand-in, because a real one has a token of its own, and
    /// an old tab is let in again only once this browser has been handed that one. It answers the
    /// script's question as the page does, 426, takes the WebSocket that follows, and says one
    /// thing on it, which the tab then shows. Until it takes one it refuses each, as security
    /// software does that lets HTTP through and no WebSocket: the tab says that it stands still.
    /// </remarks>
    /// <param name="browser">The provisioned family.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task InARealBrowserATabSaysThatBrowserAIIsGoneAndIsConnectedAgainOnceItIsBack(string browser)
    {
        const string Banner = "() => 'banner=' + (document.getElementById('banner').hidden ? 'hidden' : document.getElementById('banner').textContent)";
        const string Said = "The stream is open again.";

        await InABrowserAsync(browser, async (rig, client, session, evaluateAsync) =>
        {
            _ = await CallAsync(client, "browser_navigate", new JsonObject
            {
                ["url"] = await rig.HandOutAsync(),
                [SessionToolSurface.SessionParameter] = session,
                [SessionToolSurface.WhyParameter] = "the suite opening BrowserAI's own page the way a person's start does",
            });

            await Assert.That(await WaitForAsync(() => rig.Page.Tabs?.Connected is 1)).IsTrue();
            await Assert.That(await evaluateAsync(Banner)).Contains("banner=hidden");

            var port = rig.Gate.Port;

            // With nothing said to the tab first, as when the background was ended.
            await rig.Page.DisposeAsync();

            await Assert.That(await WaitForAsync(async () => (await evaluateAsync(Banner)).Contains("BrowserAI is not answering this page.", StringComparison.Ordinal))).IsTrue();

            var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());

            _ = builder.WebHost.UseKestrelCore().ConfigureKestrel(options => options.Listen(System.Net.IPAddress.Loopback, port));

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
                    context.Response.StatusCode = context.Request.Path == "/events" ? StatusCodes.Status426UpgradeRequired : StatusCodes.Status404NotFound;
                    return;
                }

                using var socket = await context.WebSockets.AcceptWebSocketAsync();

                await socket.SendAsync(System.Text.Encoding.UTF8.GetBytes($"{{\"event\":\"closing\",\"data\":{{\"sentence\":\"{Said}\"}}}}"), WebSocketMessageType.Text, endOfMessage: true, context.RequestAborted);
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, context.RequestAborted);
            });

            await back.StartAsync();

            await Assert.That(await WaitForAsync(async () => (await evaluateAsync(Banner)).Contains("keeps this page from staying up to date", StringComparison.Ordinal))).IsTrue();

            takes.SetResult();

            await Assert.That(await WaitForAsync(async () => (await evaluateAsync(Banner)).Contains(Said, StringComparison.Ordinal))).IsTrue();
        });
    }

    /// <summary>Runs an arm against a page of its own in a headless browser of its own, and ends the browser's session after it.</summary>
    /// <param name="browser">The provisioned family.</param>
    /// <param name="act">The arm, handed the page, the session's client, the session, and what runs a function in the tab chosen.</param>
    /// <returns>The arm.</returns>
    private static async Task InABrowserAsync(string browser, Func<PageRig, RawStdioClient, string, Func<string, Task<string>>, Task> act)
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

        await using var rig = await PageRig.CreateAsync();
        using var scratch = await ScratchDirectory.CreateAsync($"page-tabs-{browser}");

        var session = Path.Combine(scratch.Path, "page-session");

        await using var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, PublishedSlice.Mcp, scratch.Path, PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        _ = await CallAsync(client, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "the suite opening BrowserAI's own page in a headless browser",
            ["browser"] = browser,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        try
        {
            await act(rig, client, session, async function =>
                TextOf(await CallAsync(client, "browser_evaluate", new JsonObject
                {
                    ["function"] = function,
                    [SessionToolSurface.SessionParameter] = session,
                    [SessionToolSurface.WhyParameter] = "the suite reading what BrowserAI's own page shows",
                })));
        }
        finally
        {
            _ = await CallAsync(client, SessionToolSurface.Destroy, new JsonObject
            {
                ["directory"] = session,
                [SessionToolSurface.WhyParameter] = "the page suite finished with its session",
            });
        }
    }

    /// <summary>
    /// In a real browser the conversations page draws a line for each conversation and each
    /// session, a click on a card shows what it is beside the map, and when a new state
    /// arrives the keyboard focus is on the card it was on and the choice is kept.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>46 a, the maintainer's choice of 2026-10-11</b>: the views are live, and the focus
    /// stays where it was when a new state arrives. The write-up of that day found the focus
    /// lost on every state, because the focused element was replaced with the page's main
    /// part. <b>40 a</b>: C's map, its lines drawn by the page's script from where the cards
    /// are, and its inspector for whatever is clicked.
    /// </para>
    /// <para>
    /// <b>The new state is told from the old by a mark</b> the arm sets on the old main
    /// part, which a replacement takes away; the change that sends it is a session's browser
    /// closing, which the inspector it chose then says.
    /// </para>
    /// <para>
    /// ⚠️ <b>Corrected 2026-10-13 by addition</b> (previously the paragraph above, and the arm
    /// waited for the mark alone): a replacement is not yet the change's. The page's draw
    /// starts a folder measurement on the thread pool and sends its first state once it is
    /// in, so a measurement late enough to land after the mark could take the mark away with
    /// the browser still drawn open. The arm waits until the mark is gone and the inspector
    /// says the browser is closed, and then reads the focus and the choice. Found by the
    /// sweep of the maintainer's 154 c, and planted red the same day on Chromium, with the
    /// measurement held until after the mark: the old wait took the measurement's state, and
    /// the inspector still said the browser was open.
    /// </para>
    /// </remarks>
    /// <param name="browser">The provisioned family.</param>
    /// <returns>The assertion task.</returns>
    [Test]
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

        PublishedSlice.EnsureFresh();

        await using var rig = await PageRig.CreateAsync();
        using var scratch = await ScratchDirectory.CreateAsync($"page-map-{browser}");

        rig.Sessions.Snapshot = DashboardTests.Busy();

        var address = await rig.HandOutAsync(PageKind.Sessions);
        var session = Path.Combine(scratch.Path, "map-session");
        var node = "n-s-" + BrowserAI.App.Page.CensusPageSessions.IdOf(DashboardTests.CheckoutRounding);

        await using var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, PublishedSlice.Mcp, scratch.Path, PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        _ = await CallAsync(client, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "the suite opening BrowserAI's own map in a headless browser",
            ["browser"] = browser,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        try
        {
            async Task<string> evaluateAsync(string function) =>
                TextOf(await CallAsync(client, "browser_evaluate", new JsonObject
                {
                    ["function"] = function,
                    [SessionToolSurface.SessionParameter] = session,
                    [SessionToolSurface.WhyParameter] = "the suite reading what BrowserAI's own map shows",
                }));

            // A window wide enough for the map, which a narrower one shows as a list.
            _ = await CallAsync(client, "browser_resize", new JsonObject
            {
                ["width"] = 1440,
                ["height"] = 900,
                [SessionToolSurface.SessionParameter] = session,
                [SessionToolSurface.WhyParameter] = "the suite giving the map the width it is drawn at",
            });

            _ = await CallAsync(client, "browser_navigate", new JsonObject
            {
                ["url"] = address,
                [SessionToolSurface.SessionParameter] = session,
                [SessionToolSurface.WhyParameter] = "the suite opening BrowserAI's conversations page the way --sessions does",
            });

            await Assert.That(await WaitForAsync(() => rig.Page.Tabs?.Connected is 1)).IsTrue();

            // One line from each conversation to BrowserAI and one on from it to each session
            // and to a conversation's "No browser yet": three conversations, three sessions,
            // one kept, and one with no browser.
            await Assert.That(await WaitForAsync(async () =>
                (await evaluateAsync("() => 'wires=' + document.querySelectorAll('#wires path.wire').length")).Contains("wires=7", StringComparison.Ordinal))).IsTrue();

            // A click on a session's card shows what it is, and the card keeps the focus.
            _ = await evaluateAsync($"() => {{ const card = document.getElementById('{node}'); card.focus(); card.click(); return 'clicked'; }}");

            await Assert.That(await evaluateAsync($"() => 'shown=' + !document.getElementById('inspect-{node[2..]}').hidden")).Contains("shown=true");
            await Assert.That(await evaluateAsync($"() => 'pressed=' + document.getElementById('{node}').getAttribute('aria-pressed')")).Contains("pressed=true");

            // A new state: the session's browser closes.
            _ = await evaluateAsync("() => { document.querySelector('#main > *').dataset.old = 'yes'; return 'marked'; }");

            rig.Sessions.Snapshot = DashboardTests.Busy(checkoutOpen: false);
            rig.Clock.Advance(BrowserAI.App.Page.PageService.HoldsWatchPeriod);

            // ⚠️ The closed view itself is waited for since 2026-10-13, by the sweep of the
            // maintainer's 154 c (previously any state that took the mark away, and then the
            // inspector read): the draw starts a folder measurement on the thread pool, whose
            // first state goes out once it is in, and a measurement late enough to land after
            // the mark took it away with the browser still drawn open. browser_evaluate answers
            // "### Result" and the value in quotes, so the value is looked for in the answer.
            async Task<bool> closedViewDrawnAsync()
            {
                var drawn = await evaluateAsync($"() => (document.querySelector('[data-old]') ? 'mark=kept' : 'mark=gone') + ' ' + document.getElementById('inspect-{node[2..]}').textContent");

                return drawn.Contains("mark=gone", StringComparison.Ordinal) && drawn.Contains("No browser open", StringComparison.Ordinal);
            }

            await Assert.That(await WaitForAsync(closedViewDrawnAsync)).IsTrue();

            await Assert.That(await evaluateAsync("() => 'focus=' + (document.activeElement ? document.activeElement.id : '')")).Contains($"focus={node}");
            await Assert.That(await evaluateAsync($"() => 'shown=' + !document.getElementById('inspect-{node[2..]}').hidden")).Contains("shown=true");
            await Assert.That(await evaluateAsync("() => 'wires=' + document.querySelectorAll('#wires path.wire').length")).Contains("wires=7");
        }
        finally
        {
            _ = await CallAsync(client, SessionToolSurface.Destroy, new JsonObject
            {
                ["directory"] = session,
                [SessionToolSurface.WhyParameter] = "the page suite finished with its session",
            });
        }
    }

    /// <summary>
    /// In a real browser a button pressed on one state and let go after the next still does what it
    /// says, and the inspector stays where it was scrolled to.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-12-28.</b> A new state replaces the page's main part, so the button a person
    /// was pressing was gone when they let go: the browser gives the click to what the two elements
    /// have in common, which is no button, and nothing happened. The inspector is a new element
    /// with every state as well, and stood at its top again. While agents work a state comes every
    /// second or so.
    /// </para>
    /// <para>
    /// <b>The mouse is the browser's own</b>, moved, pressed and let go through the tools, because
    /// a click made by a script has no press to lose. A state sent while the button is held is
    /// known to have arrived by the figures sent after it, which are drawn at once.
    /// </para>
    /// <para>
    /// <b>Red with the <c>pointerdown</c> listener taken out of <see cref="PageAssets.Script"/></b>:
    /// the state is drawn under the held mouse, and the click lands on no button. <b>And with the
    /// two lines that put <c>scrollTop</c> back taken out of its <c>draw</c></b>: the inspector
    /// reads zero.
    /// </para>
    /// <para>
    /// <b>And a finger, the same day</b>, whose click the browser sends in a task of its own, after
    /// the state that waited had been drawn. <b>Red with the <c>pointerup</c> listener of
    /// <see cref="PageAssets.Script"/> calling <c>letGo</c> for every pointer</b>: the button is gone
    /// from the page 50 ms after the finger, <i>kept=false</i>. <b>And with the line that sets
    /// <c>lifted</c> taken out of it</b>: the last state is never drawn.
    /// </para>
    /// </remarks>
    /// <param name="browser">The provisioned family.</param>
    /// <returns>The assertion task.</returns>
    [Test]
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

        PublishedSlice.EnsureFresh();

        await using var rig = await PageRig.CreateAsync();
        using var scratch = await ScratchDirectory.CreateAsync($"page-press-{browser}");

        var checkout = BrowserAI.App.Page.CensusPageSessions.IdOf(DashboardTests.CheckoutRounding);
        var button = "ib-open-session-" + checkout;

        rig.Sessions.Snapshot = DashboardTests.Busy();
        rig.Usage.Reading = new UsageReading(new ProcessCounters(0, 46 * MiB, 30 * MiB), [], [new SessionReading(checkout, 0, 400 * MiB, 100 * MiB, 141 * MiB)], 4);

        var address = await rig.HandOutAsync(PageKind.Sessions);
        var session = Path.Combine(scratch.Path, "press-session");

        await using var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, PublishedSlice.Mcp, scratch.Path, PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        _ = await CallAsync(client, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "the suite pressing a button of BrowserAI's own page in a headless browser",
            ["browser"] = browser,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        try
        {
            async Task<string> evaluateAsync(string function) =>
                TextOf(await CallAsync(client, "browser_evaluate", new JsonObject
                {
                    ["function"] = function,
                    [SessionToolSurface.SessionParameter] = session,
                    [SessionToolSurface.WhyParameter] = "the suite reading what BrowserAI's own page shows",
                }));

            async Task mouseAsync(string tool, JsonObject arguments)
            {
                arguments[SessionToolSurface.SessionParameter] = session;
                arguments[SessionToolSurface.WhyParameter] = "the suite pressing a button the way a hand does, held for a while";

                _ = await CallAsync(client, tool, arguments);
            }

            // Wide enough for the map, and low enough that the inspector has to be scrolled.
            _ = await CallAsync(client, "browser_resize", new JsonObject
            {
                ["width"] = 1440,
                ["height"] = 420,
                [SessionToolSurface.SessionParameter] = session,
                [SessionToolSurface.WhyParameter] = "the suite giving the page a low window",
            });

            _ = await CallAsync(client, "browser_navigate", new JsonObject
            {
                ["url"] = address,
                [SessionToolSurface.SessionParameter] = session,
                [SessionToolSurface.WhyParameter] = "the suite opening BrowserAI's conversations page the way --sessions does",
            });

            await Assert.That(await WaitForAsync(() => rig.Page.Tabs?.Connected is 1)).IsTrue();
            await Assert.That(await WaitForAsync(async () =>
                (await evaluateAsync("() => 'wires=' + document.querySelectorAll('#wires path.wire').length")).Contains("wires=7", StringComparison.Ordinal))).IsTrue();

            // The first seconds of the watch are over before anything is pressed: what they find
            // new, and the measurement they start, send states of their own.
            rig.Clock.Advance(BrowserAI.App.Page.PageService.HoldsWatchPeriod);
            await Assert.That(await WaitForAsync(() => rig.Folders.Measured >= 2)).IsTrue();

            // The button at the foot of the inspector, scrolled into sight, and where it stands.
            var read = await evaluateAsync(
                $"() => {{ document.getElementById('n-s-{checkout}').click(); const box = document.getElementById('inspector'); const pressed = document.getElementById('{button}'); pressed.scrollIntoView({{ block: 'center' }});"
                + " const at = pressed.getBoundingClientRect(); window.clicked = 'nothing yet';"
                + " document.addEventListener('click', (event) => { const hit = event.target.closest('button'); window.clicked = hit ? hit.id : 'no button'; }, true);"
                + " document.querySelector('#main > *').dataset.old = 'yes';"
                + " return 'x=' + Math.round(at.left + at.width / 2) + ' y=' + Math.round(at.top + at.height / 2) + ' scrolled=' + Math.round(box.scrollTop); }");

            await Assert.That(MeasureOf(read, "scrolled")).IsGreaterThan(0).Because("an inspector that is not scrolled would stay where it is by itself: " + read);

            await mouseAsync("browser_mouse_move_xy", new JsonObject { ["x"] = MeasureOf(read, "x"), ["y"] = MeasureOf(read, "y") });
            await mouseAsync("browser_mouse_down", []);

            // Held: the session's browser closes, and figures read after that follow it.
            rig.Sessions.Snapshot = DashboardTests.Busy(checkoutOpen: false);
            rig.Clock.Advance(BrowserAI.App.Page.PageService.HoldsWatchPeriod);
            rig.Usage.Reading = new UsageReading(new ProcessCounters(0, 46 * MiB, 30 * MiB), [], [new SessionReading(checkout, 0, 700 * MiB, 77 * MiB, 141 * MiB)], 4);
            rig.Clock.Advance(BrowserAI.App.Page.PageService.UsageInterval);

            await Assert.That(await WaitForAsync(async () =>
                (await evaluateAsync($"() => 'own=' + document.querySelector('[data-usage=\"{UsageContent.SessionKey(checkout, "own")}\"]').textContent")).Contains("own=777 MB", StringComparison.Ordinal))).IsTrue();

            await mouseAsync("browser_mouse_up", []);

            await Assert.That(await evaluateAsync("() => 'clicked=' + window.clicked")).Contains("clicked=" + button);
            await Assert.That(await WaitForAsync(() => rig.Host.Opened.Contains(DashboardTests.CheckoutRounding))).IsTrue();

            // Let go, the state that waited is drawn, and the inspector is where it was.
            await Assert.That(await WaitForAsync(async () =>
            {
                var drawn = await evaluateAsync($"() => (document.querySelector('[data-old]') ? 'mark=kept' : 'mark=gone') + ' ' + document.getElementById('inspect-s-{checkout}').textContent");

                return drawn.Contains("mark=gone", StringComparison.Ordinal) && drawn.Contains("No browser open", StringComparison.Ordinal);
            })).IsTrue();

            var after = await evaluateAsync("() => { const box = document.getElementById('inspector'); return 'scrolled=' + Math.round(box.scrollTop) + ' end=' + Math.round(box.scrollHeight - box.clientHeight); }");

            // The panel says other words now, so its foot can be a line higher than it was, and an
            // engine may stand half a pixel off either.
            await Assert.That(Math.Abs(MeasureOf(after, "scrolled") - Math.Min(MeasureOf(read, "scrolled"), MeasureOf(after, "end")))).IsLessThanOrEqualTo(1).Because($"{read}, and after it {after}");

            // A finger. The two events are the script's own, because no tool here presses with
            // one, and the click between them and the state is what the arm is about.
            static string finger(string name, int buttons) =>
                $"window.finger.dispatchEvent(new PointerEvent('{name}', {{ bubbles: true, button: 0, buttons: {buttons}, pointerType: 'touch' }}));";

            Task<string> pressWithAFingerAsync() => evaluateAsync(
                $"() => {{ document.querySelector('#main > *').dataset.old = 'yes'; window.finger = document.getElementById('{button}'); window.clicked = 'nothing yet'; {finger("pointerdown", 1)} return 'pressed'; }}");

            async Task stateArrivesAsync(bool checkoutOpen, int own)
            {
                rig.Sessions.Snapshot = DashboardTests.Busy(checkoutOpen);
                rig.Clock.Advance(BrowserAI.App.Page.PageService.HoldsWatchPeriod);
                rig.Usage.Reading = new UsageReading(new ProcessCounters(0, 46 * MiB, 30 * MiB), [], [new SessionReading(checkout, 0, 700 * MiB, own * MiB, 141 * MiB)], 4);
                rig.Clock.Advance(BrowserAI.App.Page.PageService.UsageInterval);

                await Assert.That(await WaitForAsync(async () =>
                    (await evaluateAsync($"() => 'own=' + document.querySelector('[data-usage=\"{UsageContent.SessionKey(checkout, "own")}\"]').textContent")).Contains($"own={700 + own} MB", StringComparison.Ordinal))).IsTrue();
            }

            Task<bool> stateIsDrawnAsync() => WaitForAsync(async () =>
                (await evaluateAsync("() => document.querySelector('[data-old]') ? 'mark=kept' : 'mark=gone'")).Contains("mark=gone", StringComparison.Ordinal));

            _ = await pressWithAFingerAsync();
            await stateArrivesAsync(checkoutOpen: true, own: 78);

            // The click comes in a task of its own, a moment after the finger is gone.
            await Assert.That(await evaluateAsync(
                $"async () => {{ {finger("pointerup", 0)} await new Promise((later) => setTimeout(later, 50)); const kept = window.finger.isConnected; window.finger.click(); return 'kept=' + kept + ' clicked=' + window.clicked; }}"))
                .Contains("kept=true clicked=" + button);
            await Assert.That(await WaitForAsync(() => rig.Host.Opened.Count is 2)).IsTrue();
            await Assert.That(await stateIsDrawnAsync()).IsTrue();

            // And a finger that made no click holds the page back no longer than one can take.
            _ = await pressWithAFingerAsync();
            await stateArrivesAsync(checkoutOpen: false, own: 79);
            _ = await evaluateAsync($"() => {{ {finger("pointerup", 0)} return 'let go'; }}");
            await Assert.That(await stateIsDrawnAsync()).IsTrue();
        }
        finally
        {
            _ = await CallAsync(client, SessionToolSurface.Destroy, new JsonObject
            {
                ["directory"] = session,
                [SessionToolSurface.WhyParameter] = "the page suite finished with its session",
            });
        }
    }

    /// <summary>
    /// In a real browser a new state leaves the page as it stands where only its countdowns' ends
    /// have moved, and text a person has selected stays selected over one that says something new.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-12-28.</b> While a call runs its session's countdown starts again with every
    /// second, so with an update waiting the update page was replaced once a second, and what a
    /// person had selected in it, to copy a folder or a version, was gone each time.
    /// </para>
    /// <para>
    /// <b>Red with <c>if (!moveEnds(state.html))</c> taken out of the <c>draw</c> of
    /// <see cref="PageAssets.Script"/></b>, at the first <i>mark=kept</i>; <b>and with the line
    /// <c>if (kept) { select(kept); }</c> taken out of its <c>drawAll</c></b>, at the selection
    /// after the second conversation came.
    /// </para>
    /// </remarks>
    /// <param name="browser">The provisioned family.</param>
    /// <returns>The assertion task.</returns>
    [Test]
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

        PublishedSlice.EnsureFresh();

        // A hidden browser that reads the release notes and closes at a moment, and others after it.
        static UpdateHoldSnapshot held(DateTimeOffset closes, params string[] purposes) =>
            new(DateTimeOffset.UnixEpoch, UpdateHoldState.Held, "9.9.9", [.. purposes.Select((purpose, index) => new HoldingSession($@"C:\work\hidden-{index}", purpose, closes))], [], []);

        const string Notes = "Reads the release notes";

        var closes = DateTimeOffset.UnixEpoch.AddMinutes(50);
        var holds = new SetHolds { Snapshot = held(closes, Notes) };

        await using var rig = await PageRig.CreateAsync(holds: holds);
        using var scratch = await ScratchDirectory.CreateAsync($"page-selection-{browser}");

        var address = await rig.HandOutAsync(PageKind.Update);
        var session = Path.Combine(scratch.Path, "selection-session");

        await using var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, PublishedSlice.Mcp, scratch.Path, PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        _ = await CallAsync(client, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "the suite selecting text on BrowserAI's own page in a headless browser",
            ["browser"] = browser,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        try
        {
            async Task<string> evaluateAsync(string function) =>
                TextOf(await CallAsync(client, "browser_evaluate", new JsonObject
                {
                    ["function"] = function,
                    [SessionToolSurface.SessionParameter] = session,
                    [SessionToolSurface.WhyParameter] = "the suite reading what BrowserAI's own page shows",
                }));

            Task<string> stateOfThePageAsync() => evaluateAsync(
                "() => (document.querySelector('[data-old]') ? 'mark=kept' : 'mark=gone') + ' selected=<' + getSelection().toString() + '>'");

            async Task shownAsync(UpdateHoldSnapshot snapshot, string condition)
            {
                holds.Snapshot = snapshot;
                rig.Clock.Advance(BrowserAI.App.Page.PageService.HoldsWatchPeriod);
                await Assert.That(await WaitForAsync(async () => (await evaluateAsync($"() => 'there=' + ({condition})")).Contains("there=true", StringComparison.Ordinal))).IsTrue();
            }

            static string endsAt(DateTimeOffset moment) =>
                $"document.querySelector('#hidden [data-ends-at]').dataset.endsAt === '{moment.ToUnixTimeMilliseconds()}'";

            _ = await CallAsync(client, "browser_navigate", new JsonObject
            {
                ["url"] = address,
                [SessionToolSurface.SessionParameter] = session,
                [SessionToolSurface.WhyParameter] = "the suite opening BrowserAI's update page the way a notification does",
            });

            await Assert.That(await WaitForAsync(() => rig.Page.Tabs?.Connected is 1)).IsTrue();

            // A minute on, the states a tab is sent as it connects are behind it.
            closes += TimeSpan.FromMinutes(1);
            await shownAsync(held(closes, Notes), endsAt(closes));

            _ = await evaluateAsync(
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

            // And where the words are no longer there, nothing else is selected in their place.
            await shownAsync(held(closes, "Fills in the order form"), $"!document.getElementById('hidden').textContent.includes('{Notes}')");
            await Assert.That(await stateOfThePageAsync()).Contains("selected=<>");
        }
        finally
        {
            _ = await CallAsync(client, SessionToolSurface.Destroy, new JsonObject
            {
                ["directory"] = session,
                [SessionToolSurface.WhyParameter] = "the page suite finished with its session",
            });
        }
    }

    /// <summary>
    /// In a real browser the home's folder buttons are links of the install's scheme carrying
    /// the page's token, and the line about the browser's question sits under the first of
    /// them, put there by the page's script.
    /// </summary>
    /// <remarks>
    /// <b>55 a, 70 a and 73 b, the maintainer's words of 2026-10-11 verbatim: <i>"55 a"</i>,
    /// <i>"70 a"</i> and <i>"73 b"</i>.</b> No link is followed: a click hands the link to
    /// Windows, which starts whatever the scheme names, and nothing here registers one. The
    /// scheme is the test pack's, never the shipping one.
    /// </remarks>
    /// <param name="browser">The provisioned family.</param>
    /// <returns>The assertion task.</returns>
    [Test]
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

        PublishedSlice.EnsureFresh();

        await using var rig = await PageRig.CreateAsync(registration: new FakeRegistration { State = DashboardTests.Apps() }, facts: facts => facts with { LinkScheme = "browserai-test" });
        using var scratch = await ScratchDirectory.CreateAsync($"page-links-{browser}");

        var address = await rig.HandOutAsync();
        var session = Path.Combine(scratch.Path, "links-session");

        await using var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, PublishedSlice.Mcp, scratch.Path, PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        _ = await CallAsync(client, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "the suite reading BrowserAI's own folder links in a headless browser",
            ["browser"] = browser,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        try
        {
            async Task<string> evaluateAsync(string function) =>
                TextOf(await CallAsync(client, "browser_evaluate", new JsonObject
                {
                    ["function"] = function,
                    [SessionToolSurface.SessionParameter] = session,
                    [SessionToolSurface.WhyParameter] = "the suite reading BrowserAI's own folder links",
                }));

            _ = await CallAsync(client, "browser_navigate", new JsonObject
            {
                ["url"] = address,
                [SessionToolSurface.SessionParameter] = session,
                [SessionToolSurface.WhyParameter] = "the suite opening BrowserAI's home the way a person's start does",
            });

            await Assert.That(await WaitForAsync(() => rig.Page.Tabs?.Connected is 1)).IsTrue();

            await Assert.That(await evaluateAsync("() => 'links=' + document.querySelectorAll('a[data-link=\"open-folder\"]').length")).Contains("links=3");
            await Assert.That(await evaluateAsync("() => document.querySelector('a[data-link]').getAttribute('href')"))
                .Contains($"browserai-test:open-folder?folder=install&t={rig.Gate.Token}");

            // The script's one line, under the row that holds the first link, and only one.
            await Assert.That(await WaitForAsync(async () =>
                (await evaluateAsync("() => 'hints=' + document.querySelectorAll('.link-hint').length")).Contains("hints=1", StringComparison.Ordinal))).IsTrue();
            await Assert.That(await evaluateAsync("() => document.querySelector('.link-hint').textContent")).Contains(PageContent.LinkHint);
            await Assert.That(await evaluateAsync("() => 'under=' + (document.querySelector('a[data-link]').closest('.btn-row').nextElementSibling === document.querySelector('.link-hint'))"))
                .Contains("under=true");
        }
        finally
        {
            _ = await CallAsync(client, SessionToolSurface.Destroy, new JsonObject
            {
                ["directory"] = session,
                [SessionToolSurface.WhyParameter] = "the page suite finished with its session",
            });
        }
    }

    /// <summary>
    /// In a real browser every line of the map says its state in a word, a conversation's half
    /// of its line carries a strand for each state its sessions have, the legend draws a
    /// sample of each line, an address that names a session opens with it chosen and a new
    /// state keeps it, the inspector points at the card chosen, and the arrow keys move
    /// between cards.
    /// </summary>
    /// <remarks>
    /// <b>60, the maintainer's choice of 2026-10-11, variant C</b>, in his words verbatim
    /// <i>"60 I like C"</i>, of the variants put to him after he found the four lines hard to
    /// tell apart and the cards' being clickable unclear; and the session page dropped, its
    /// links opening the map with the session chosen. The markup each of these is drawn from
    /// is <see cref="ConversationsMapTests"/>'.
    /// </remarks>
    /// <param name="browser">The provisioned family.</param>
    /// <returns>The assertion task.</returns>
    [Test]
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

        PublishedSlice.EnsureFresh();

        await using var rig = await PageRig.CreateAsync();
        using var scratch = await ScratchDirectory.CreateAsync($"page-lines-{browser}");

        rig.Sessions.Snapshot = ConversationsMapTests.Mixed();

        var address = await rig.HandOutAsync(PageKind.Sessions);
        var session = Path.Combine(scratch.Path, "lines-session");
        var pricing = BrowserAI.App.Page.CensusPageSessions.IdOf(ConversationsMapTests.Pricing);

        await using var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, PublishedSlice.Mcp, scratch.Path, PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        _ = await CallAsync(client, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "the suite reading the lines of BrowserAI's own map in a headless browser",
            ["browser"] = browser,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        try
        {
            async Task<string> evaluateAsync(string function) =>
                TextOf(await CallAsync(client, "browser_evaluate", new JsonObject
                {
                    ["function"] = function,
                    [SessionToolSurface.SessionParameter] = session,
                    [SessionToolSurface.WhyParameter] = "the suite reading what BrowserAI's own map draws",
                }));

            async Task pressAsync(string key) =>
                _ = await CallAsync(client, "browser_press_key", new JsonObject
                {
                    ["key"] = key,
                    [SessionToolSurface.SessionParameter] = session,
                    [SessionToolSurface.WhyParameter] = "the suite moving between the map's cards the way a keyboard does",
                });

            async Task openAsync(string url)
            {
                _ = await CallAsync(client, "browser_navigate", new JsonObject
                {
                    ["url"] = url,
                    [SessionToolSurface.SessionParameter] = session,
                    [SessionToolSurface.WhyParameter] = "the suite opening BrowserAI's conversations page",
                });

                await Assert.That(await WaitForAsync(() => rig.Page.Tabs?.Connected is 1)).IsTrue();
            }

            _ = await CallAsync(client, "browser_resize", new JsonObject
            {
                ["width"] = 1440,
                ["height"] = 900,
                [SessionToolSurface.SessionParameter] = session,
                [SessionToolSurface.WhyParameter] = "the suite giving the map the width it is drawn at",
            });

            await openAsync(address);

            // Once the script has drawn the lines, which it does in one go, labels and all, so the
            // count is read at once and not waited for: five lines on from BrowserAI, each
            // named, a closed browser, a window and a hidden one for the first conversation, the
            // second's "No browser yet", and the kept session.
            await Assert.That(await WaitForAsync(async () =>
                !(await evaluateAsync("() => 'wires=' + document.querySelectorAll('#wires path.wire').length")).Contains("wires=0", StringComparison.Ordinal))).IsTrue();
            await Assert.That(await evaluateAsync("() => 'labels=' + document.querySelectorAll('#wires .lab').length")).Contains("labels=5");
            await Assert.That(await evaluateAsync("() => [...document.querySelectorAll('#wires .lab text')].map((text) => text.textContent).sort().join('|')"))
                .Contains("Hidden|Kept|No browser|No browser|On screen");

            // The first conversation's half carries one strand for each of its three states.
            await Assert.That(await evaluateAsync("() => 'strands=' + document.querySelectorAll('#wires .route[data-part=\"left\"][data-row=\"c-401-0\"] path.wire').length")).Contains("strands=3");
            await Assert.That(await evaluateAsync("() => [...document.querySelectorAll('#wires .route[data-part=\"left\"][data-row=\"c-401-0\"] path.wire')].map((wire) => wire.getAttribute('class')).join('|')"))
                .Contains("wire w|wire h|wire c");
            await Assert.That(await evaluateAsync("() => 'wires=' + document.querySelectorAll('#wires path.wire').length")).Contains("wires=9");

            // The legend draws a sample of each of the four lines, with its word.
            await Assert.That(await evaluateAsync("() => [...document.querySelectorAll('.legend-row svg.sample')].map((box) => box.dataset.sample + ':' + box.querySelectorAll('path.wire').length + ':' + box.querySelectorAll('.lab').length).join('|')"))
                .Contains("w:1:1|h:1:1|c:1:1|k:1:1");

            // A card chosen: the inspector points at it.
            _ = await evaluateAsync("() => { document.getElementById('n-c-401-0').click(); return 'clicked'; }");

            await Assert.That(await evaluateAsync("() => 'pointing=' + document.getElementById('inspector').classList.contains('pointing')")).Contains("pointing=true");

            // The arrow keys move between cards: right from a conversation is BrowserAI, and right
            // again a session of that conversation's row.
            _ = await evaluateAsync("() => { document.getElementById('n-c-401-0').focus(); return 'focused'; }");
            await pressAsync("ArrowRight");

            await Assert.That(await evaluateAsync("() => 'focus=' + (document.activeElement ? document.activeElement.id : '')")).Contains("focus=n-hub");

            await pressAsync("ArrowRight");

            await Assert.That(await evaluateAsync("() => 'focus=' + (document.activeElement ? document.activeElement.id : '')")).Contains("focus=n-s-");

            // An address that names a session opens with that session chosen, the page's script
            // having run by the time the navigation returns, and a new state keeps it.
            await openAsync(address + "&id=" + pricing);

            await Assert.That(await evaluateAsync($"() => 'shown=' + !document.getElementById('inspect-s-{pricing}').hidden + ',pressed=' + document.getElementById('n-s-{pricing}').getAttribute('aria-pressed')"))
                .Contains("shown=true,pressed=true");

            _ = await evaluateAsync("() => { document.querySelector('#main > *').dataset.old = 'yes'; return 'marked'; }");

            rig.Sessions.Snapshot = ConversationsMapTests.Mixed(historyOpen: true);
            rig.Clock.Advance(BrowserAI.App.Page.PageService.HoldsWatchPeriod);

            await Assert.That(await WaitForAsync(async () =>
                (await evaluateAsync("() => document.querySelector('[data-old]') ? 'old' : 'replaced'")).Contains("replaced", StringComparison.Ordinal))).IsTrue();
            await Assert.That(await evaluateAsync($"() => 'shown=' + !document.getElementById('inspect-s-{pricing}').hidden + ',pressed=' + document.getElementById('n-s-{pricing}').getAttribute('aria-pressed')"))
                .Contains("shown=true,pressed=true");
        }
        finally
        {
            _ = await CallAsync(client, SessionToolSurface.Destroy, new JsonObject
            {
                ["directory"] = session,
                [SessionToolSurface.WhyParameter] = "the page suite finished with its session",
            });
        }
    }

    /// <summary>
    /// In a real browser the conversations page draws its map at forty rows, past the eight
    /// rows and twelve sessions it once stopped at: every line is drawn and named, every row's
    /// two cards share a row, the map is no wider than at three rows and only taller, and
    /// nothing on the page is wider than the window; BrowserAI's column runs beside every row
    /// and a click down it chooses BrowserAI; scrolled to its last row with a session of it
    /// chosen, BrowserAI's card and the inspector are both in view; and a step right into
    /// BrowserAI's column and a step right again land on the row the first step came from.
    /// </summary>
    /// <remarks>
    /// <b>The maintainer's request of 2026-10-13</b>, in his words verbatim: <i>"Feature
    /// request. Right now I see "There are too many conversations and sessions to draw as a
    /// map, so they are listed.". Can we make it so that this still draws on a map. The page
    /// can become longer (not wider) if need be."</i> The forty rows arrive as the next state of
    /// a tab drawn with three (46 a), so both measurements are of one tab at one window size.
    /// The markup is <see cref="DashboardTests.TheMapIsDrawnWhateverTheNumberOfConversationsAndSessions"/>'.
    /// </remarks>
    /// <param name="browser">The provisioned family.</param>
    /// <returns>The assertion task.</returns>
    [Test]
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

        PublishedSlice.EnsureFresh();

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

        _ = await CallAsync(client, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "the suite reading BrowserAI's own map of forty rows in a headless browser",
            ["browser"] = browser,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        try
        {
            async Task<string> evaluateAsync(string function) =>
                TextOf(await CallAsync(client, "browser_evaluate", new JsonObject
                {
                    ["function"] = function,
                    [SessionToolSurface.SessionParameter] = session,
                    [SessionToolSurface.WhyParameter] = "the suite measuring BrowserAI's own map",
                }));

            async Task pressAsync(string key) =>
                _ = await CallAsync(client, "browser_press_key", new JsonObject
                {
                    ["key"] = key,
                    [SessionToolSurface.SessionParameter] = session,
                    [SessionToolSurface.WhyParameter] = "the suite moving between the map's cards the way a keyboard does",
                });

            _ = await CallAsync(client, "browser_resize", new JsonObject
            {
                ["width"] = 1440,
                ["height"] = 900,
                [SessionToolSurface.SessionParameter] = session,
                [SessionToolSurface.WhyParameter] = "the suite giving the map the width it is drawn at",
            });

            _ = await CallAsync(client, "browser_navigate", new JsonObject
            {
                ["url"] = address,
                [SessionToolSurface.SessionParameter] = session,
                [SessionToolSurface.WhyParameter] = "the suite opening BrowserAI's conversations page",
            });

            await Assert.That(await WaitForAsync(() => rig.Page.Tabs?.Connected is 1)).IsTrue();
            await Assert.That(await WaitForAsync(async () =>
                !(await evaluateAsync("() => 'wires=' + document.querySelectorAll('#wires path.wire').length")).Contains("wires=0", StringComparison.Ordinal))).IsTrue();

            // Three rows: the map's width and height, and a map that fits the window.
            var atThree = await evaluateAsync(MapMeasure);

            await Assert.That(atThree).Contains("map=grid list=none tall=false");

            // Forty rows, as the tab's next state.
            _ = await evaluateAsync("() => { document.querySelector('#main > *').dataset.old = 'yes'; return 'marked'; }");

            rig.Sessions.Snapshot = forty;
            rig.Clock.Advance(BrowserAI.App.Page.PageService.HoldsWatchPeriod);

            // The forty rows' state itself, and not the first state to take the mark away: the
            // folder measurement the first draw started sends a state of its own when it is in,
            // at a moment no arm chooses, as the arm above found on 2026-10-13. The state is told
            // by its last session, which the map and the list both name, so that a page that
            // draws no map is read at once and not waited for.
            await Assert.That(await WaitForAsync(async () =>
                (await evaluateAsync($"() => (document.querySelector('[data-old]') ? 'mark=kept' : 'mark=gone') + ' forty=' + document.getElementById('main').innerHTML.includes('{lastHeld}')"))
                    .Contains("mark=gone forty=true", StringComparison.Ordinal))).IsTrue();
            await Assert.That(await evaluateAsync("() => 'rows=' + document.querySelectorAll('.map-rows > .left').length + '.'")).Contains("rows=40.");

            // A strand for each state of each conversation, a line on from BrowserAI to each
            // session and to each "No browser yet", and a word on each of those.
            await Assert.That(await evaluateAsync("() => 'wires=' + document.querySelectorAll('#wires path.wire').length")).Contains($"wires={strands + named}");
            await Assert.That(await evaluateAsync("() => 'labels=' + document.querySelectorAll('#wires .lab').length")).Contains($"labels={named}");

            // Still the map, no wider than at three rows and taller, and no page wider than the window.
            var atForty = await evaluateAsync(MapMeasure);

            await Assert.That(atForty).Contains("map=grid list=none tall=true");
            await Assert.That(atForty).Contains("wider=false");
            await Assert.That(atThree).Contains("wider=false");
            await Assert.That(MeasureOf(atForty, "width")).IsLessThanOrEqualTo(MeasureOf(atThree, "width"));
            await Assert.That(MeasureOf(atForty, "height")).IsGreaterThan(MeasureOf(atThree, "height"));

            // Each row's two cards on one row, the rows down the page in order, and BrowserAI's
            // column beside every one of them.
            await Assert.That(await evaluateAsync(MapRows)).Contains("rows=40 misplaced=0 column=every");

            // A click on BrowserAI's column far below its card chooses BrowserAI.
            _ = await evaluateAsync("() => { document.querySelector('.hub-cell').click(); return 'clicked'; }");

            await Assert.That(await evaluateAsync("() => 'shown=' + !document.getElementById('inspect-hub').hidden + ',pressed=' + document.getElementById('n-hub').getAttribute('aria-pressed')"))
                .Contains("shown=true,pressed=true");

            // The page scrolled to its last row and a session of the last conversation that has one chosen.
            _ = await evaluateAsync("() => { const rows = document.querySelectorAll('.map-rows > .right'); rows[rows.length - 1].scrollIntoView({ block: 'end' }); return 'scrolled'; }");
            _ = await evaluateAsync($"() => {{ document.querySelector('.right[data-row=\"{last.Key}\"] .node').click(); return 'clicked'; }}");

            await Assert.That(await evaluateAsync(InView)).Contains("scrolled=true hub=in inspector=in pointing=true");

            // Right into BrowserAI's column from a conversation at the bottom of the window, far
            // below BrowserAI's own card at its top, and right again: one of that conversation's
            // sessions, and not the row nearest the card.
            _ = await evaluateAsync($"() => {{ const card = document.getElementById('n-{middle.Key}'); card.scrollIntoView({{ block: 'end' }}); card.focus({{ preventScroll: true }}); return 'focused'; }}");
            await pressAsync("ArrowRight");

            await Assert.That(await evaluateAsync("() => 'focus=' + (document.activeElement ? document.activeElement.id : '')")).Contains("focus=n-hub");

            await pressAsync("ArrowRight");

            await Assert.That(await evaluateAsync("() => { const cell = document.activeElement ? document.activeElement.closest('[data-row]') : null; return 'row=' + (cell ? cell.dataset.row : '') + '.'; }"))
                .Contains($"row={middle.Key}.");
        }
        finally
        {
            _ = await CallAsync(client, SessionToolSurface.Destroy, new JsonObject
            {
                ["directory"] = session,
                [SessionToolSurface.WhyParameter] = "the page suite finished with its session",
            });
        }
    }

    /// <summary>
    /// What the tall map's arm reads of the map: its width and height, whether the map and the
    /// list are shown, whether the script marked the map tall, and whether anything on the page
    /// is wider than the window.
    /// </summary>
    private const string MapMeasure =
        "() => { const map = document.getElementById('map'); const box = map.getBoundingClientRect(); const root = document.documentElement;"
        + " return 'width=' + Math.round(box.width) + ' height=' + Math.round(box.height)"
        + " + ' map=' + getComputedStyle(document.querySelector('.map-layout')).display + ' list=' + getComputedStyle(document.querySelector('.list-view')).display"
        + " + ' tall=' + map.classList.contains('tall') + ' wider=' + (root.scrollWidth > root.clientWidth); }";

    /// <summary>
    /// How many of the map's rows have their two cards off one row or above the row before, and
    /// whether BrowserAI's column runs from the first row's top to the last row's bottom.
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

    /// <summary>Whether the page is scrolled more than a window down, BrowserAI's card and the inspector are inside the window, and the inspector points at the card chosen.</summary>
    private const string InView =
        "() => { const inside = (element) => { const box = element.getBoundingClientRect(); return box.top >= 0 && box.bottom <= window.innerHeight ? 'in' : 'out'; };"
        + " const inspector = document.getElementById('inspector');"
        + " return 'scrolled=' + (window.scrollY > window.innerHeight) + ' hub=' + inside(document.getElementById('n-hub')) + ' inspector=' + inside(inspector)"
        + " + ' pointing=' + inspector.classList.contains('pointing'); }";

    /// <summary>One number of what <see cref="MapMeasure"/> read.</summary>
    /// <param name="measured">What it read.</param>
    /// <param name="name">The number's name.</param>
    /// <returns>The number.</returns>
    private static int MeasureOf(string measured, string name) =>
        int.Parse(Regex.Match(measured, name + "=(?<value>[0-9]+)").Groups["value"].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The address a tab shows once the address it was handed is swapped: the token taken out (74 a).</summary>
    /// <param name="handed">The address the start was handed.</param>
    /// <returns>The plain address.</returns>
    private static string PlainAddressOf(string handed)
    {
        var uri = new Uri(handed);
        var rest = uri.PathAndQuery[(uri.PathAndQuery.IndexOf('/', 1, StringComparison.Ordinal) + 1)..];

        return $"{uri.Scheme}://{uri.Authority}/{rest}";
    }

    /// <summary>The session's tabs, as <c>browser_tabs</c> lists them.</summary>
    /// <param name="client">The session's client.</param>
    /// <param name="session">The session.</param>
    /// <returns>The list's text.</returns>
    private static async Task<string> TabsAsync(RawStdioClient client, string session) =>
        TextOf(await CallAsync(client, "browser_tabs", new JsonObject
        {
            ["action"] = "list",
            [SessionToolSurface.SessionParameter] = session,
            [SessionToolSurface.WhyParameter] = "the suite reading which tabs are open",
        }));

    /// <summary>Makes one of the session's tabs the one later calls act on.</summary>
    /// <param name="client">The session's client.</param>
    /// <param name="session">The session.</param>
    /// <param name="index">The tab's index in the list.</param>
    /// <returns>The work.</returns>
    private static async Task SelectAsync(RawStdioClient client, string session, int index) =>
        _ = await CallAsync(client, "browser_tabs", new JsonObject
        {
            ["action"] = "select",
            ["index"] = index,
            [SessionToolSurface.SessionParameter] = session,
            [SessionToolSurface.WhyParameter] = "the suite turning to one of BrowserAI's own tabs",
        });

    /// <summary>The index of the tab a list shows at an address, or <see langword="null"/>.</summary>
    /// <remarks>Each tab is one line: a dash, its index and a colon, then on one of them <c>(current)</c>, then its title in square brackets and its address in parentheses.</remarks>
    /// <param name="list">The list's text.</param>
    /// <param name="address">The address.</param>
    /// <returns>The index.</returns>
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

    private static async Task<bool> WaitForAsync(Func<bool> condition) =>
        await WaitForAsync(() => Task.FromResult(condition()));

    private static async Task<bool> WaitForAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + TestDefaults.BrowserHang;

        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                return false;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100));
        }

        return true;
    }

    private static string TextOf(JsonObject result) =>
        string.Join(
            "\n",
            (result["content"]?.AsArray() ?? [])
                .Where(block => (string?)block!["type"] == "text")
                .Select(block => (string?)block!["text"] ?? string.Empty));

    private static async Task<JsonObject> CallAsync(RawStdioClient client, string tool, JsonObject arguments)
    {
        var envelope = await client.EnvelopeAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        });

        return envelope["result"]?.AsObject()
            ?? throw new InvalidOperationException(
                $"'{tool}' answered with a JSON-RPC error and no result: {envelope.ToJsonString()}");
    }

    /// <summary>What holds the update, as the arm sets it.</summary>
    private sealed class SetHolds : IUpdateHolds
    {
        public required UpdateHoldSnapshot Snapshot { get; set; }

        public Task<UpdateHoldSnapshot> ReadAsync() => Task.FromResult(Snapshot);

        public UpdateHoldSnapshot ReadCountdown() => Snapshot;

        public Task<string?> InstallNowAsync(string version, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    }
}
