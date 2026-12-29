// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.App.Page;
using BrowserAI.Coordination;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// The page in the browser tab, driven through its own listener: what it says, what its buttons
/// do, which tab wins, and how long the listener stays up.
/// </summary>
/// <remarks>
/// Every test drives the product's <see cref="PageService"/> over raw HTTP on <c>127.0.0.1</c>, as
/// the page's own script does. The running servers and the desktop are stand-ins, and where a
/// minute matters the clock is a <see cref="ManualClock"/>.
/// </remarks>
internal sealed class PageServiceTests
{
    /// <summary>The instant every rig's clock starts at, so a time the test writes and a time the page reads are on one clock.</summary>
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    /// <summary>
    /// The home says which BrowserAI this is and the install page where everything is, with the
    /// command an app starts folded under its details. A link out opens a new tab with no referrer.
    /// </summary>
    [Test]
    public async Task TheHomeSaysWhatIsInstalledTheInstallPageWhereThingsAreAndNeitherCarriesAnythingInline()
    {
        await using var rig = await PageRig.CreateAsync();

        var page = await PageRig.GetAsync(await rig.HandOutAsync());

        await Assert.That(page.Status).IsEqualTo(200).Because(page.Raw);
        await Assert.That(page.Header("Content-Type")).IsEqualTo("text/html; charset=utf-8");
        await Assert.That(page.Body).Contains("<span class=\"version\">9.0.0</span>");
        await Assert.That(page.Body).Contains("<dt>Version</dt><dd>9.0.0, ");

        var install = await PageRig.GetAsync(rig.Root + "install?tab=1");

        await Assert.That(install.Body).Contains(PageContent.Text(rig.Facts.InstallRoot));
        await Assert.That(install.Body).Contains(PageContent.Text(rig.Facts.DataRoot));
        await Assert.That(install.Body).Contains(PageContent.Text(rig.Facts.LogDirectory));

        var trouble = install.Body[install.Body.IndexOf("<details class=\"trouble\"", StringComparison.Ordinal)..];

        await Assert.That(trouble).Contains(PageContent.Text(rig.Facts.ServerCommand));
        await Assert.That(install.Body.IndexOf(PageContent.Text(rig.Facts.ServerCommand), StringComparison.Ordinal))
            .IsGreaterThan(install.Body.IndexOf("<details class=\"trouble\"", StringComparison.Ordinal)).Because("the command a client starts is folded");

        await Assert.That(page.Body).Contains($"href=\"{PageContent.GuideUrl}\" target=\"_blank\" rel=\"noopener noreferrer\"");
        await Assert.That(page.Body).Contains("<script src=\"page.js\" defer></script>");
        await Assert.That(page.Body).Contains("data-tab=\"1\"");

        // Nothing for the content security policy to refuse: one script element with a source, no style
        // attribute and no inline handler.
        await Assert.That(page.Body.Split("<script").Length).IsEqualTo(2);
        await Assert.That(page.Body).DoesNotContain(" style=");
        await Assert.That(page.Body).DoesNotContain(" onclick=");
        await Assert.That(page.Body).DoesNotContain(" onerror=");

        var script = await PageRig.GetAsync(rig.Root + "page.js");

        await Assert.That(script.Status).IsEqualTo(200);
        await Assert.That(script.Header("Content-Type")).IsEqualTo("text/javascript; charset=utf-8");
        await Assert.That(script.Body).Contains("new URL('events?tab='");
        await Assert.That(script.Body).Contains("new WebSocket(address)");

        // What the banner says once BrowserAI stops answering is in the page and not in the script. Only
        // an installed build points at the Start Menu: on another build that entry starts another BrowserAI.
        await Assert.That(page.Body).Contains("data-unanswered=\"" + PageContent.Text("BrowserAI is not answering this page. Start BrowserAI from the Start Menu, and it opens its page again in a new tab.") + "\"");
        await Assert.That(script.Body).Contains("say(unanswered)");
        await Assert.That(script.Body).DoesNotContain("Start Menu");

        await using (var notInstalled = await PageRig.CreateAsync(installed: false))
        {
            var bare = await PageRig.GetAsync(await notInstalled.HandOutAsync());

            await Assert.That(bare.Body).Contains("data-unanswered=\"" + PageContent.Text("BrowserAI is not answering this page.") + "\"");
        }

        var style = await PageRig.GetAsync(rig.Root + "page.css");

        await Assert.That(style.Status).IsEqualTo(200);
        await Assert.That(style.Header("Content-Type")).IsEqualTo("text/css; charset=utf-8");
    }

    /// <summary>
    /// The page has no update check, no offer of a package and no install of its own: the background's
    /// update core does those. A request for one is refused like any action the page does not have.
    /// </summary>
    [Test]
    public async Task TheOldUpdateActionsAreActionsThePageDoesNotHave()
    {
        await using var rig = await PageRig.CreateAsync();

        _ = await rig.HandOutAsync();

        foreach (var body in new[]
        {
            """{"action":"check-updates"}""",
            """{"action":"stop-check"}""",
            """{"action":"install-update","version":"9.2.0"}""",
        })
        {
            var answer = await rig.ActAsync(body);

            await Assert.That(answer.Status).IsEqualTo(404).Because(body);
            await Assert.That(answer.Body).IsEmpty();
        }
    }

    /// <summary>
    /// The conversations page lists each session once, under the conversation that uses it, and apart
    /// the sessions BrowserAI keeps. It offers no close, and refuses one that is sent anyway.
    /// </summary>
    [Test]
    public async Task TheConversationsPageListsEachSessionOnceUnderItsConversationAndOffersNoClose()
    {
        await using var rig = await PageRig.CreateAsync();

        var host = Description(
            900,
            ServerDescription.Roles.Host,
            [
                new HeldSession(@"C:\sessions\driven", "reads the docs", BrowserOpen: true, DrivenBy: "claude-code", DrivenThrough: 301, IdleCloseAt: Now.AddMinutes(9)),
                new HeldSession(@"C:\sessions\kept", "checks the shop", BrowserOpen: true, Kept: true, IdleCloseAt: Now.AddMinutes(7)),
                new HeldSession(@"C:\sessions\window", "fills the form", BrowserOpen: true, Headed: true, Kept: true, NeverCloses: true),
            ]);

        rig.Sessions.Snapshot = CensusPageSessions.Compose(
            Now,
            [
                (@"C:\install\live\301-0.live", Description(301, ServerDescription.Roles.Relay, [])),
                (@"C:\install\live\900-0.live", host),
                (@"C:\install\live\302-0.live", Description(302, ServerDescription.Roles.Relay, []) with { Client = new ClientIdentity("codex-mcp-client", "Codex", "0.155.0") }),
                (@"C:\install\live\303-0.live", Description(303, ServerDescription.Roles.Relay, [])),
            ],
            []);

        var page = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Sessions));
        var body = page.Body;
        var list = body[body.IndexOf("<div class=\"list-view\">", StringComparison.Ordinal)..];

        await Assert.That(page.Status).IsEqualTo(200).Because(page.Raw);
        await Assert.That(body).Contains(PageContent.Text("Every chat in an AI app that uses BrowserAI, and the browser sessions it opened. Nothing can be closed from this page: an agent closes its own browser, and a conversation ends when its app closes it."));

        // The session in use stands inside its conversation's card.
        foreach (var name in new[] { "driven", "kept", "window" })
        {
            await Assert.That(list.Split($"<p class=\"sess-name\">{name}</p>").Length - 1).IsEqualTo(1).Because(name);
        }

        var first = list[list.IndexOf("<article class=\"card convo\" id=\"convo-c-301-1\">", StringComparison.Ordinal)..];

        await Assert.That(first[..first.IndexOf("</article>", StringComparison.Ordinal)]).Contains("<p class=\"sess-name\">driven</p>");

        // The two kept sessions apart, with what keeps them.
        await Assert.That(list).Contains("Kept after their conversation ended");
        await Assert.That(list).Contains("<h3>2 sessions with no conversation</h3>");
        await Assert.That(list).Contains(PageContent.Text("BrowserAI keeps each browser as it was, so a conversation can pick its session up again. If none does, the browser closes by itself after its idle time, unless it is set never to close."));
        await Assert.That(list).Contains("A window on your screen, set never to close by itself.");

        // Each conversation by its app, also an app that gave no name, and one with no browser says so.
        await Assert.That(list).Contains("<h3>Codex in work</h3>");
        await Assert.That(list).Contains("<h3>Unnamed app in work</h3>");
        await Assert.That(list.Split("No browser yet. This conversation is connected and has not opened a session.").Length - 1).IsEqualTo(2);

        await Assert.That(body).DoesNotContain("pid ");
        await Assert.That(body).DoesNotContain("Driven by");
        await Assert.That(body).DoesNotContain("type=\"checkbox\"");
        await Assert.That(body).DoesNotContain("close-servers");

        var answer = await rig.ActAsync("""{"action":"close-servers","servers":["301-1"]}""");

        await Assert.That(answer.Status).IsEqualTo(404);
        await Assert.That(answer.Body).IsEmpty();
    }

    /// <summary>
    /// The conversations page names each conversation the way the person sees it, with its app after
    /// it, and lists a VS Code window's tabs together under the window, where the first of them stands.
    /// </summary>
    [Test]
    public async Task TheConversationsPageNamesEachConversationAndListsAWindowsTabsUnderIt()
    {
        await using var rig = await PageRig.CreateAsync();

        var window = new ClientWindow("1200-134360600000000000", @"C:\Source\BrowserAI");
        var composed = CensusPageSessions.Compose(
            Now,
            [
                (@"C:\install\live\900-0.live", Description(900, ServerDescription.Roles.Host, [])),
                (@"C:\install\live\301-0.live", Description(301, ServerDescription.Roles.Relay, []) with { Client = ClaudeCode }),
                (@"C:\install\live\302-0.live", Description(302, ServerDescription.Roles.Relay, []) with { Client = ClaudeCode }),
                (@"C:\install\live\303-0.live", Description(303, ServerDescription.Roles.Relay, []) with { Client = ClaudeCode }),
                (@"C:\install\live\304-0.live", Description(304, ServerDescription.Roles.Relay, []) with { Client = ClaudeCode }),
            ],
            []);

        rig.Sessions.Snapshot = composed with
        {
            Servers =
            [
                .. composed.Servers.Select(server => server.Description.ProcessId switch
                {
                    301 => server with { Conversation = new ConversationName("Fix the <login> bug", IsTitle: true), Window = window },
                    302 => server with { Conversation = new ConversationName("Claude Code in one", IsTitle: false) },
                    303 => server with { Conversation = new ConversationName("unnamed conversation in BrowserAI", IsTitle: false), Window = window },
                    304 => server with { Conversation = ClientFolder.Unnamed("Claude Code", @"C:\work") },
                    _ => server,
                }),
            ],
        };

        var page = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Sessions));
        var list = page.Body[page.Body.IndexOf("<div class=\"list-view\">", StringComparison.Ordinal)..];

        await Assert.That(page.Status).IsEqualTo(200).Because(page.Raw);

        var heading = list.IndexOf("VS Code window on BrowserAI", StringComparison.Ordinal);
        var titled = list.IndexOf("<h3>" + PageContent.Text("\"Fix the <login> bug\"") + "</h3>", StringComparison.Ordinal);
        var unnamed = list.IndexOf("<h3>unnamed conversation in BrowserAI</h3>", StringComparison.Ordinal);
        var terminal = list.IndexOf("<h3>Claude Code in one</h3>", StringComparison.Ordinal);
        var own = list.IndexOf("<h3>Claude Code in work</h3>", StringComparison.Ordinal);

        await Assert.That(new[] { heading, titled, unnamed, terminal, own }.All(at => at >= 0)).IsTrue().Because(list);
        await Assert.That(heading).IsLessThan(titled);
        await Assert.That(titled).IsLessThan(unnamed);
        await Assert.That(unnamed).IsLessThan(terminal);
        await Assert.That(terminal).IsLessThan(own);

        // The app after each name, a window's tab marked as VS Code's.
        await Assert.That(list).Contains("Claude Code 2.1.296, in VS Code");
        await Assert.That(list.Split("Claude Code 2.1.296<span class=\"sep\"").Length - 1).IsEqualTo(2);
    }


    /// <remarks>
    /// No action takes a command or a path, so a request the page did not compose can at worst open
    /// a folder BrowserAI already shows.
    /// </remarks>
    [Test]
    public async Task AnActionNamesWhatItOpensByANameThePageWasGivenAndNeverByAPath()
    {
        await using var rig = await PageRig.CreateAsync();

        var server = Server(301, "claude-code", null);

        rig.Sessions.Snapshot = new SessionsSnapshot(Now, [server], []);

        _ = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Sessions));

        await Assert.That((await rig.ActAsync("""{"action":"open-folder","folder":"install"}""")).Status).IsEqualTo(204);
        await Assert.That((await rig.ActAsync("""{"action":"open-folder","folder":"data"}""")).Status).IsEqualTo(204);
        await Assert.That((await rig.ActAsync("""{"action":"open-folder","folder":"logs"}""")).Status).IsEqualTo(204);
        await Assert.That((await rig.ActAsync($$"""{"action":"open-session","session":"{{server.Sessions[0].Id}}"}""")).Status).IsEqualTo(204);

        await Assert.That(rig.Host.Opened.ToArray()).IsEquivalentTo(
            [rig.Facts.InstallRoot!, rig.Facts.DataRoot, rig.Facts.LogDirectory, server.Sessions[0].Directory]);

        string[] refused =
        [
            """{"action":"open-folder","folder":"C:\\Windows"}""",
            """{"action":"open-session","session":"C:\\Windows"}""",
            """{"action":"open-session","session":"0000000000000000"}""",
            """{"action":"run","command":"calc.exe"}""",
            """{"folder":"install"}""",
            """not json""",
        ];

        foreach (var body in refused)
        {
            var answer = await rig.ActAsync(body);

            await Assert.That(answer.Status).IsEqualTo(404).Because(body);
            await Assert.That(answer.Body).IsEmpty();
        }

        await Assert.That(rig.Host.Opened.Count).IsEqualTo(4);
    }

    /// <summary>
    /// A folder that Windows does not open is said to the tab that asked for it, for one of BrowserAI's own and
    /// for a session's.
    /// </summary>
    [Test]
    public async Task AFolderThatWindowsDoesNotOpenIsSaidToTheTabThatAskedForIt()
    {
        await using var rig = await PageRig.CreateAsync();

        var server = Server(301, "claude-code", null);

        rig.Sessions.Snapshot = new SessionsSnapshot(Now, [server], []);
        rig.Host.Opens = false;

        _ = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Sessions));

        foreach (var (body, folder) in new[]
        {
            ("""{"action":"open-folder","folder":"logs"}""", rig.Facts.LogDirectory),
            ($$"""{"action":"open-session","session":"{{server.Sessions[0].Id}}"}""", server.Sessions[0].Directory),
        })
        {
            var answer = await rig.ActAsync(body);

            await Assert.That(answer.Status).IsEqualTo(200).Because(body);
            await Assert.That(answer.Body).IsEqualTo($"Windows did not open the folder {folder}. Check whether it is still there.");
        }

        await Assert.That(rig.Host.Opened.Count).IsEqualTo(2);
    }

    /// <summary>
    /// Once a newer tab's stream arrives, the older one is told it was replaced and its stream ends,
    /// also when the older tab loads again. A reload of the newest keeps its place.
    /// </summary>
    /// <remarks>
    /// A page cannot bring an existing tab forward, so a second click in the Start Menu opens a new
    /// tab. The older tab's script answers the event with <c>window.close()</c>.
    /// </remarks>
    [Test]
    public async Task TheNewestTabWinsAndAnOlderTabIsToldItWasReplaced()
    {
        await using var rig = await PageRig.CreateAsync();

        _ = await rig.HandOutAsync();

        using var first = await rig.StreamAsync(rig.Gate.Root, 1);

        await Assert.That(await first.NextNamedAsync(PageEvents.State)).IsNotNull();

        // A second Start Menu click: a new address, the same listener.
        var second = await rig.HandOutAsync();

        await Assert.That(second).IsEqualTo(rig.Gate.Root + "?tab=2");

        using var newer = await rig.StreamAsync(rig.Gate.Root, 2);

        await Assert.That(await newer.NextNamedAsync(PageEvents.State)).IsNotNull();
        await Assert.That(await first.NextNamedAsync(PageEvents.Superseded)).IsNotNull();
        await Assert.That(await first.EndAsync()).IsTrue();

        // The old tab loaded again is told at once.
        using var reloaded = await rig.StreamAsync(rig.Gate.Root, 1);

        await Assert.That((await reloaded.NextAsync())?.Name).IsEqualTo(PageEvents.Superseded);
        await Assert.That(await reloaded.EndAsync()).IsTrue();

        // The newest loaded again keeps its place.
        newer.Dispose();

        using var again = await rig.StreamAsync(rig.Gate.Root, 2);

        await Assert.That((await again.NextAsync())?.Name).IsEqualTo(PageEvents.State);
        await Assert.That(await WaitForAsync(() => rig.Page.Tabs?.Connected is 1)).IsTrue();
    }

    /// <summary>
    /// An older address, as from the browser's history or with no number at all, works once the newer tab
    /// has gone. A tab that opens after it with a higher number replaces it again.
    /// </summary>
    [Test]
    [Arguments(1)]
    [Arguments(0)]
    public async Task AnOlderAddressWorksWhenNoNewerTabIsOpen(int older)
    {
        await using var rig = await PageRig.CreateAsync();

        _ = await rig.HandOutAsync();
        _ = await rig.HandOutAsync();

        using (var newest = await rig.StreamAsync(rig.Gate.Root, 2))
        {
            await Assert.That(await newest.NextNamedAsync(PageEvents.State)).IsNotNull();
        }

        await Assert.That(await WaitForAsync(() => rig.Page.Tabs?.Connected is 0)).IsTrue();

        using var reopened = await rig.StreamAsync(rig.Gate.Root, older);

        await Assert.That((await reopened.NextAsync())?.Name).IsEqualTo(PageEvents.State);
        await Assert.That(rig.Page.Tabs?.Connected).IsEqualTo(1);

        using var again = await rig.StreamAsync(rig.Gate.Root, 2);

        await Assert.That((await again.NextAsync())?.Name).IsEqualTo(PageEvents.State);
        await Assert.That(await reopened.NextNamedAsync(PageEvents.Superseded)).IsNotNull();
        await Assert.That(await reopened.EndAsync()).IsTrue();
    }

    /// <summary>
    /// A browser sends the cookies of every server on this PC to each of them. The page opens with 16 KB
    /// of them, at the first address and at the one without the token.
    /// </summary>
    [Test]
    public async Task ThePageOpensInABrowserThatHoldsTheCookiesOfOtherServersOnThisPc()
    {
        await using var rig = await PageRig.CreateAsync();

        var address = new Uri(await rig.HandOutAsync());
        var host = $"Host: {rig.Gate.Host}";
        var others = string.Concat(Enumerable.Range(1, 4).Select(number => $"server-{number}={new string('x', 4000)}; "));

        var first = await RawHttp.SendAsync(address.Port, RawHttp.Get(address.Port, address.PathAndQuery, host, "Sec-Fetch-Site: none", "Cookie: " + others.TrimEnd(' ', ';')));

        await Assert.That(first.Status).IsEqualTo(303);

        var page = await RawHttp.SendAsync(address.Port, RawHttp.Get(address.Port, first.Header("Location")!, host, "Sec-Fetch-Site: none", $"Cookie: {others}{rig.Gate.CookieName}={rig.Gate.Token}"));

        await Assert.That(page.Status).IsEqualTo(200);
        await Assert.That(page.Body).Contains("<span class=\"version\">9.0.0</span>");
    }

    /// <summary>
    /// A tab whose browser stands still is let go of after so many events, also in the middle of a send.
    /// A tab beside it that reads gets every event and stays.
    /// </summary>
    [Test]
    public async Task ATabThatReadsNothingIsLetGoOfAndATabThatReadsStays()
    {
        await using var rig = await PageRig.CreateAsync();

        _ = await rig.HandOutAsync();

        using var still = await rig.StreamAsync(rig.Gate.Root, 1);
        using var reads = await rig.StreamAsync(rig.Gate.Root, 1);

        await Assert.That(await reads.NextNamedAsync(PageEvents.State)).IsNotNull();
        await Assert.That(rig.Page.Tabs?.Connected).IsEqualTo(2);

        // Large enough to fill what Windows and Kestrel keep between the two ends.
        var large = new PageEvent("large", $"\"{new string('x', 256 * 1024)}\"");
        var sent = 0;

        while (rig.Page.Tabs!.Connected is 2 && sent < TabStream.MaximumWaitingEvents * 4)
        {
            rig.Page.Tabs.Broadcast(_ => large);
            sent++;

            // The tab that reads sets the pace, so nothing waits for that one.
            await Assert.That(await reads.NextNamedAsync("large")).IsNotNull();
        }

        await Assert.That(await WaitForAsync(() => rig.Page.Tabs.Connected is 1)).IsTrue()
            .Because($"a tab that read nothing was sent {sent} events of 256 KB");
        await Assert.That(sent).IsGreaterThan(TabStream.MaximumWaitingEvents);
        await Assert.That(await still.EndAsync()).IsTrue();
        await Assert.That(still.Farewell).IsNull();

        rig.Page.Tabs.Broadcast(_ => large);

        await Assert.That(await reads.NextNamedAsync("large")).IsNotNull();
    }

    /// <summary>
    /// The listener stays up while the background runs, however long after its last tab. A background
    /// that starts again over the same data root takes the same port and goes on numbering tabs, and
    /// takes a port Windows picks where another program holds that one.
    /// </summary>
    /// <remarks>
    /// Firefox remembers "Always allow" for opening BrowserAI per address, port included, so the
    /// address a folder link is clicked from has to outlive the last tab and a restart.
    /// </remarks>
    [Test]
    public async Task TheListenerStaysUpWhileTheBackgroundRunsAndARestartTakesItsLastPortAgain()
    {
        using var scratch = await ScratchDirectory.CreateAsync("page-memory");
        var memory = PageListenerMemoryFile.In(scratch.Path);
        int port;
        string firstToken;
        string firstName;
        string kept;

        await using (var rig = await PageRig.CreateAsync(memory: memory))
        {
            var first = await rig.HandOutAsync();

            port = rig.Gate.Port;
            firstToken = rig.Gate.Token;
            firstName = rig.Gate.Name;

            // What the address bar shows, and a kept tab and the history hold on to.
            kept = rig.Gate.CookiePath + "sessions?tab=1";

            // Ten minutes with no tab, with the background's loop asking on every one of them.
            using (var tab = await rig.StreamAsync(rig.Gate.Root, 1))
            {
                await Assert.That(await tab.NextNamedAsync(PageEvents.State)).IsNotNull();
            }

            await Assert.That(await WaitForAsync(() => rig.Page.Tabs?.Connected is 0)).IsTrue();

            for (var minute = 0; minute < 10; minute++)
            {
                rig.Clock.Advance(TimeSpan.FromMinutes(1));
                await Assert.That(await rig.Page.TryStopAsync(final: false)).IsFalse().Because($"minute {minute + 1} after the last tab left");
            }

            await Assert.That(rig.Page.IsServing).IsTrue();
            await Assert.That((await PageRig.GetAsync(first)).Status).IsEqualTo(200);

            await Assert.That(await rig.HandOutAsync()).IsEqualTo(rig.Gate.Root + "?tab=2");

            // The background's own end stops it.
            await Assert.That(await rig.Page.TryStopAsync(final: true)).IsTrue();
            await Assert.That(rig.Page.IsServing).IsFalse();
        }

        var remembered = await memory.ReadAsync();

        await Assert.That(remembered.Port).IsEqualTo(port);
        await Assert.That(remembered.Tab).IsEqualTo(2);

        await Assert.That(remembered.Name).IsEqualTo(firstName);

        // Started again over the same data root: the same port and name, a new token, and the tabs numbered on.
        await using (var again = await PageRig.CreateAsync(memory: memory))
        {
            var address = await again.HandOutAsync();

            await Assert.That(again.Gate.Port).IsEqualTo(port);
            await Assert.That(again.Gate.Token).IsNotEqualTo(firstToken);
            await Assert.That(address).IsEqualTo(again.Gate.Root + "?tab=3");

            // The address kept from before the restart opens with the cookie that this visit set.
            var host = $"Host: {again.Gate.Host}";
            var cookie = $"Cookie: {again.Gate.CookieName}={again.Gate.Token}";

            await Assert.That((await RawHttp.SendAsync(port, RawHttp.Get(port, kept, host, cookie))).Status).IsEqualTo(200);
            await Assert.That((await RawHttp.SendAsync(port, RawHttp.Get(port, kept, host, $"Cookie: {again.Gate.CookieName}={firstToken}"))).Status).IsEqualTo(404);
        }

        // That port is taken by another program: a port Windows picks, remembered for the next start.
        using var holder = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp)
        {
            ExclusiveAddressUse = true,
        };

        holder.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, port));
        holder.Listen();

        using var logs = new CapturingLoggerProvider();

        await using var moved = await PageRig.CreateAsync(logs: logs, memory: memory);

        _ = await moved.HandOutAsync();

        await Assert.That(moved.Gate.Port).IsNotEqualTo(port);
        await Assert.That((await memory.ReadAsync()).Port).IsEqualTo(moved.Gate.Port);

        // Whatever has the old port now may have been asked for the old name, so the new port has a new one.
        await Assert.That(moved.Gate.Name).IsNotEqualTo(firstName);
        await Assert.That((await memory.ReadAsync()).Name).IsEqualTo(moved.Gate.Name);
        await Assert.That(logs.Logged($"last port, {port}, is taken")).IsTrue();
    }

    /// <summary>
    /// No other server on this PC is sent the page's cookie, not for any address that it can know.
    /// </summary>
    /// <remarks>
    /// A browser keeps one cookie jar for all ports of <c>127.0.0.1</c>, and a page on another port is
    /// the same site to it, so neither the port nor <c>SameSite</c> keeps the cookie from going there.
    /// The path does. .NET's <see cref="System.Net.CookieContainer"/> has the same two rules.
    /// </remarks>
    [Test]
    public async Task NoServerOnAnotherPortOfThisPcIsSentThePagesCookie()
    {
        await using var rig = await PageRig.CreateAsync();

        var address = new Uri(await rig.HandOutAsync(PageKind.Sessions));
        var swap = await RawHttp.SendAsync(address.Port, RawHttp.Get(address.Port, address.PathAndQuery, $"Host: {rig.Gate.Host}", "Sec-Fetch-Site: none"));
        var jar = new System.Net.CookieContainer();

        jar.SetCookies(address, swap.Header("Set-Cookie")!);

        var other = $"http://127.0.0.1:{address.Port + 1}";

        foreach (var target in new[] { "/", "/sessions?tab=1", "/events?tab=1", "/action", "/page.css", "/" + PageGate.NewName() + "/" })
        {
            await Assert.That(jar.GetCookieHeader(new Uri(other + target))).IsEmpty().Because(target);
        }

        // The page itself is sent it, for every address below its own. The jar has no rule for the port, so
        // the last one shows that only the name keeps the cookie from another server.
        await Assert.That(jar.GetCookieHeader(new Uri(rig.Gate.Origin + swap.Header("Location")))).IsEqualTo($"{rig.Gate.CookieName}={rig.Gate.Token}");
        await Assert.That(jar.GetCookieHeader(new Uri(rig.Gate.Origin + rig.Gate.CookiePath + "events?tab=1"))).IsNotEmpty();
        await Assert.That(jar.GetCookieHeader(new Uri(other + rig.Gate.CookiePath))).IsNotEmpty();
    }

    /// <summary>
    /// The first visit, by the address with the token, is answered with this port's cookie and the
    /// same address without the token. From then on the cookie alone admits the plain address, its
    /// stylesheet, script, event stream and actions.
    /// </summary>
    [Test]
    public async Task AFirstVisitTradesTheTokenInTheAddressForACookieAndAPlainAddress()
    {
        await using var rig = await PageRig.CreateAsync();

        var address = await rig.HandOutAsync(PageKind.Sessions);
        var uri = new Uri(address);
        var port = uri.Port;
        var token = rig.Gate.Token;
        var name = rig.Gate.Name;
        var host = $"Host: 127.0.0.1:{port}";

        await Assert.That(uri.PathAndQuery).IsEqualTo($"/{token}/{name}/sessions?tab=1");

        var swap = await RawHttp.SendAsync(port, RawHttp.Get(port, uri.PathAndQuery, host, "Sec-Fetch-Site: none"));

        await Assert.That(swap.Status).IsEqualTo(303).Because(swap.Raw);
        await Assert.That(swap.Header("Location")).IsEqualTo($"/{name}/sessions?tab=1");
        await Assert.That(swap.Header("Set-Cookie")).IsEqualTo($"browserai-{port}={token}; Path=/{name}/; HttpOnly; SameSite=Strict");
        await Assert.That(swap.Body).IsEmpty();

        var cookie = $"Cookie: browserai-{port}={token}";
        var page = await RawHttp.SendAsync(port, RawHttp.Get(port, $"/{name}/sessions?tab=1", host, "Sec-Fetch-Site: none", cookie));

        await Assert.That(page.Status).IsEqualTo(200).Because(page.Raw);
        await Assert.That(page.Body).Contains("<h1 class=\"page-title\">Conversations and browsers</h1>");
        await Assert.That(page.Values("Set-Cookie")).IsEmpty();

        // Every relative address the page names resolves under the plain one.
        await Assert.That(page.Body).Contains("href=\"page.css\"");
        await Assert.That(page.Body).Contains("src=\"page.js\"");

        foreach (var route in new[] { "page.css", "page.js" })
        {
            var asset = await RawHttp.SendAsync(port, RawHttp.Get(port, $"/{name}/{route}", host, "Sec-Fetch-Site: same-origin", cookie));

            await Assert.That(asset.Status).IsEqualTo(200).Because(route);
        }

        using (var stream = await RawEventStream.OpenThroughTheCookieAsync(rig.Gate, 1, "sessions"))
        {
            await Assert.That(stream.Status).IsEqualTo(101);
            await Assert.That(await stream.NextNamedAsync(PageEvents.State)).IsNotNull();
        }

        var acted = await RawHttp.SendAsync(port, RawHttp.Post($"/{name}/action", """{"action":"measure-sessions"}""", host, $"Origin: http://127.0.0.1:{port}", "Sec-Fetch-Site: same-origin", "Content-Type: application/json", cookie));

        await Assert.That(acted.Status).IsEqualTo(204).Because(acted.Raw);

        // With no cookie or a wrong one, the plain address is the gate's bare 404, and so is an address
        // without the name.
        foreach (var (shape, request) in new[]
        {
            ("no cookie", RawHttp.Get(port, $"/{name}/sessions?tab=1", host, "Sec-Fetch-Site: none")),
            ("another port's cookie", RawHttp.Get(port, $"/{name}/sessions?tab=1", host, "Sec-Fetch-Site: none", $"Cookie: browserai-{port + 1}={token}")),
            ("an older listener's token", RawHttp.Get(port, $"/{name}/sessions?tab=1", host, "Sec-Fetch-Site: none", $"Cookie: browserai-{port}={PageGate.NewToken()}")),
            ("no name", RawHttp.Get(port, "/sessions?tab=1", host, "Sec-Fetch-Site: none", cookie)),
            ("another name", RawHttp.Get(port, $"/{PageGate.NewName()}/sessions?tab=1", host, "Sec-Fetch-Site: none", cookie)),
        })
        {
            var refused = await RawHttp.SendAsync(port, request);

            await Assert.That(refused.Status).IsEqualTo(404).Because(shape);
            await Assert.That(refused.Body).IsEmpty().Because(shape);
        }

        // The token's address still works for an event stream and an action, for an older tab.
        using (var byTheToken = await rig.StreamAsync(rig.Gate.Root, 1, "sessions"))
        {
            await Assert.That(await byTheToken.NextNamedAsync(PageEvents.State)).IsNotNull();
        }

        await Assert.That((await rig.ActAsync("""{"action":"measure-sessions"}""")).Status).IsEqualTo(204);
    }

    /// <summary>
    /// Any number of copies of one tab stay connected and a button still works beside them, until a
    /// newer tab replaces them all.
    /// </summary>
    /// <remarks>
    /// A link opened in a new tab keeps the number of the tab it was opened from, which makes copies.
    /// There are more than <see cref="PageListener.MaximumConnections"/> here, because a stream must
    /// not count as one of the listener's ordinary connections.
    /// </remarks>
    [Test]
    public async Task AnyNumberOfCopiesOfOneTabStayConnectedUntilANewerTabReplacesThemAll()
    {
        const int Copies = PageListener.MaximumConnections + 6;

        await using var rig = await PageRig.CreateAsync();

        var address = await rig.HandOutAsync();
        var copies = new List<RawEventStream>();

        try
        {
            for (var copy = 0; copy < Copies; copy++)
            {
                copies.Add(await rig.StreamAsync(address, 1));
            }

            await Assert.That(rig.Page.Tabs?.Connected).IsEqualTo(Copies);

            foreach (var copy in copies)
            {
                await Assert.That(await copy.NextNamedAsync(PageEvents.State)).IsNotNull();
            }

            await Assert.That((await rig.ActAsync("""{"action":"read-registration"}""")).Status).IsEqualTo(204);

            // A higher number replaces every one of them.
            using var newer = await rig.StreamAsync(await rig.HandOutAsync(), 2);

            foreach (var copy in copies)
            {
                await Assert.That(await copy.NextNamedAsync(PageEvents.Superseded)).IsNotNull();
                await Assert.That(await copy.EndAsync()).IsTrue();
            }

            await Assert.That(rig.Page.Tabs?.Connected).IsEqualTo(1);
        }
        finally
        {
            foreach (var copy in copies)
            {
                copy.Dispose();
            }
        }
    }

    /// <summary>
    /// A tab's stream opens for BrowserAI's own page and for nobody else, and its address asked for
    /// without the upgrade answers 426.
    /// </summary>
    /// <remarks>
    /// A browser lets any page open a WebSocket to this address and read it, and sends our cookie
    /// along for a page on another port of this PC. Only the gate's look at <c>Origin</c> keeps what
    /// the page shows from it.
    /// </remarks>
    [Test]
    public async Task ATabsStreamOpensForOurOwnPageAndForNobodyElse()
    {
        await using var rig = await PageRig.CreateAsync();

        _ = await rig.HandOutAsync();

        var port = rig.Gate.Port;
        var host = $"Host: {rig.Gate.Host}";
        var ours = $"Origin: {rig.Gate.Origin}";
        var cookie = $"Cookie: {rig.Gate.CookieName}={rig.Gate.Token}";

        var target = rig.Gate.CookiePath + "events?tab=1&page=status";

        foreach (var (shape, headers) in new (string, string[])[]
        {
            ("another port's page, whose browser sends our cookie", [host, cookie, $"Origin: http://127.0.0.1:{port + 1}"]),
            ("another site's page", [host, cookie, "Origin: https://attacker.example"]),
            ("a page with no origin of its own", [host, cookie, "Origin: null"]),
            ("a program that names no origin", [host, cookie]),
            ("our own page with no token", [host, ours]),
            ("a rebound name", [$"Host: attacker.example:{port}", cookie, $"Origin: http://attacker.example:{port}"]),
        })
        {
            var refused = await RawHttp.SendAsync(port, RawHttp.Get(port, target, [.. headers, .. RawEventStream.UpgradeHeaders]));

            await Assert.That(refused.Status).IsEqualTo(404).Because(shape);
            await Assert.That(refused.Body).IsEmpty().Because(shape);
            await Assert.That(rig.Page.Tabs?.Connected).IsEqualTo(0).Because(shape);
        }

        var plain = await RawHttp.SendAsync(port, RawHttp.Get(port, target, host, cookie, "Sec-Fetch-Site: same-origin"));

        await Assert.That(plain.Status).IsEqualTo(426).Because(plain.Raw);
        await Assert.That(plain.Header("Upgrade")).IsEqualTo("websocket");
        await Assert.That(rig.Page.Tabs?.Connected).IsEqualTo(0);

        using var stream = await RawEventStream.OpenThroughTheCookieAsync(rig.Gate, 1);

        await Assert.That(stream.Status).IsEqualTo(101);
        await Assert.That(await stream.NextNamedAsync(PageEvents.State)).IsNotNull();
        await Assert.That(rig.Page.Tabs?.Connected).IsEqualTo(1);
    }

    /// <summary>When BrowserAI stops, every open tab is told why before its stream is closed as done.</summary>
    /// <remarks>
    /// A WebSocket that is let go of while it reads resets its connection, and the tab then loses the
    /// sentence and says that BrowserAI does not answer. The sentence and the end race, so there are
    /// many tabs, and each is read while BrowserAI stops, as a browser reads it.
    /// </remarks>
    [Test]
    public async Task EveryOpenTabIsToldWhyBrowserAIStopsBeforeItsStreamIsClosed()
    {
        const string Why = "BrowserAI's background has stopped, so this page has stopped.";

        await using var rig = await PageRig.CreateAsync();

        var address = await rig.HandOutAsync();
        var tabs = new List<RawEventStream>();

        try
        {
            for (var tab = 0; tab < 32; tab++)
            {
                tabs.Add(await rig.StreamAsync(address, 1));
                await Assert.That(await tabs[^1].NextNamedAsync(PageEvents.State)).IsNotNull();
            }

            var heard = tabs.Select(static async tab =>
            {
                var said = await tab.NextNamedAsync(PageEvents.Closing);

                return (Said: said?.Member("sentence"), Ended: await tab.EndAsync(), tab.Farewell);
            }).ToList();

            // As the background ends: the sentence, and then the page.
            rig.Page.Tell(Why);
            await rig.Page.DisposeAsync();

            foreach (var (said, ended, farewell) in await Task.WhenAll(heard))
            {
                await Assert.That(said).IsEqualTo(Why);
                await Assert.That(ended).IsTrue();
                await Assert.That(farewell).IsEqualTo(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure);
            }
        }
        finally
        {
            foreach (var tab in tabs)
            {
                tab.Dispose();
            }
        }
    }

    /// <summary>A linger tick that arrives after the tabs were disposed wakes nothing.</summary>
    /// <remarks>
    /// The tick wakes the background's loop through an object that is disposed right after the page. A timer's
    /// <c>Dispose</c> does not wait for a tick the thread pool already has, and a tick that sets a
    /// closed event throws on a pool thread, which ends the process. The tabs go before that object
    /// here because <c>Program.Background</c> disposes them in that order.
    /// </remarks>
    [Test]
    public async Task ALingerTickThatArrivesAfterTheTabsAreDisposedWakesNothing()
    {
        var clock = new ManualClock();
        var wake = new BackgroundWake();
        var tabs = new PageTabs(clock, PageTabs.ProductLinger, wake.Wake);

        // A hand-out arms the linger.
        await Assert.That(tabs.HandOut()).IsEqualTo(1);

        tabs.Dispose();
        wake.Dispose();

        // Without its guard the late tick throws the wake's ObjectDisposedException out of here.
        var late = clock.FireAfterDispose();

        await Assert.That(late).IsEqualTo(1)
            .Because("the tabs arm one linger timer, and its tick has to have run for this arm to be about anything");
    }

    /// <summary>
    /// A person's start opens the address it was handed, or writes it to the file it was asked to and
    /// opens nothing. The log names the port and never the token.
    /// </summary>
    [Test]
    public async Task AStartOpensItsAddressOrWritesItAndNeverLogsTheToken()
    {
        using var scratch = await ScratchDirectory.CreateAsync("page-opener");
        using var logs = new CapturingLoggerProvider();

        var logger = logs.CreateLogger("opener");
        var token = PageGate.NewToken();
        var address = $"http://127.0.0.1:49152/{token}/?tab=1";
        var opened = new List<string>();

        Task<bool> open(string url)
        {
            opened.Add(url);
            return Task.FromResult(true);
        }

        await Assert.That(await PageOpener.DeliverAsync(address, null, open, logger)).IsTrue();
        await Assert.That(opened).IsEquivalentTo([address]);

        var file = Path.Combine(scratch.Path, "address.txt");

        await Assert.That(await PageOpener.DeliverAsync(address, file, open, logger)).IsTrue();
        await Assert.That(await File.ReadAllTextAsync(file)).IsEqualTo(address);
        await Assert.That(opened.Count).IsEqualTo(1);

        await Assert.That(await PageOpener.DeliverAsync(null, null, open, logger)).IsFalse();
        await Assert.That(opened.Count).IsEqualTo(1);

        await Assert.That(PageOpener.WriteAddressFrom(["--write-address", file])).IsEqualTo(file);
        await Assert.That(PageOpener.WriteAddressFrom(["--write-address"])).IsNull();

        await Assert.That(logs.Records.Count).IsEqualTo(3);
        await Assert.That(logs.Records.Any(record => record.Message.Contains(token, StringComparison.Ordinal))).IsFalse();
        await Assert.That(logs.Logged("port 49152")).IsTrue();
    }

    /// <summary>An address that is not the page's is opened nowhere and written nowhere, whoever answered on the pipe.</summary>
    /// <param name="address">The address.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments("file:///C:/Windows/System32/calc.exe")]
    [Arguments("C:\\Windows\\System32\\calc.exe")]
    [Arguments("ms-settings:about")]
    [Arguments("http://example.invalid:1/")]
    [Arguments("https://127.0.0.1:1/")]
    [Arguments("not an address")]
    public async Task AnAddressThatIsNotThePagesIsNeverOpened(string address)
    {
        using var scratch = await ScratchDirectory.CreateAsync("page-opener-other");
        using var logs = new CapturingLoggerProvider();

        var opened = new List<string>();
        var file = Path.Combine(scratch.Path, "address.txt");

        Task<bool> open(string url)
        {
            opened.Add(url);
            return Task.FromResult(true);
        }

        await Assert.That(await PageOpener.DeliverAsync(address, null, open, logs.CreateLogger("opener"))).IsFalse();
        await Assert.That(await PageOpener.DeliverAsync(address, file, open, logs.CreateLogger("opener"))).IsFalse();

        await Assert.That(opened).IsEmpty();
        await Assert.That(File.Exists(file)).IsFalse();
        await Assert.That(logs.Records.Count).IsEqualTo(2);
    }

    /// <summary>Polls a condition until it holds or the hang detector runs out.</summary>
    private static async Task<bool> WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TestDefaults.InProcessHang;

        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                return false;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }

        return true;
    }

    /// <summary>A relay's client, as its greeting names Claude Code.</summary>
    private static ClientIdentity ClaudeCode { get; } = new("claude-code", Title: null, "2.1.296");

    private static ServerDescription Description(int pid, string role, IReadOnlyList<HeldSession> sessions) =>
        new(
            pid,
            1,
            null,
            @"C:\work",
            null,
            0,
            sessions,
            role);

    private static ServerEntry Server(int pid, string? client, DateTimeOffset? lastCall, string? purpose = "reads the docs", int inFlight = 0)
    {
        var directory = $@"C:\sessions\s{pid.ToString(CultureInfo.InvariantCulture)}";
        var description = new ServerDescription(
            pid,
            1,
            client is null ? null : new ClientIdentity(client, client is "claude-code" ? "Claude Code" : "Codex", client is "claude-code" ? "2.1.288" : "0.155.0"),
            @"C:\work",
            lastCall,
            inFlight,
            [new HeldSession(directory, purpose, BrowserOpen: true)]);

        return CensusPageSessions.Entry($@"C:\install\live\{pid}-0.live", description, Now);
    }
}
