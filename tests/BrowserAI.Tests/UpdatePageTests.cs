// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Globalization;
using BrowserAI.Clients;
using BrowserAI.Page;
using BrowserAI.Proxy;
using BrowserAI.Relay;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// The page about an update: what keeps a downloaded update waiting, with a countdown for each, what installing
/// now does, and the button that does it.
/// </summary>
/// <remarks>
/// The page is made from snapshots, which the background fills in the product, and served by the page's own
/// listener with a scripted background behind it. No browser and no session is started.
/// </remarks>
internal sealed class UpdatePageTests
{
    /// <summary>The moment every clock here starts at.</summary>
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    /// <summary>
    /// A waiting update is a countdown above three cards, for windows, hidden browsers and conversations, and each
    /// thing in them has its own countdown and says what ends it.
    /// </summary>
    [Test]
    public async Task TheUpdatePageSplitsWhatHoldsTheUpdateAndGivesEachItsCountdown()
    {
        var html = Render(Held());
        var at = Now.AddMinutes(50).ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

        await Assert.That(html).Contains("<h1 class=\"page-title\">Update 1.2.0 is ready to install</h1>");
        await Assert.That(html).Contains("It installs by itself once nothing uses BrowserAI, so no agent is cut off in the middle of its work.");
        await Assert.That(html).Contains($"<div class=\"clock\">{Countdown(Now.AddMinutes(50), "50:00")}</div>");
        await Assert.That(html).Contains($"Installs by itself at about {at}");
        await Assert.That(html).Contains("if nothing below is used before then. Using anything below starts its countdown again.");

        var hidden = Section(html, "hidden");

        await Assert.That(hidden).Contains("<b>hidden</b>");
        await Assert.That(hidden).Contains("&lt;b&gt;Reads&lt;/b&gt; the release notes");
        await Assert.That(hidden).Contains(Countdown(Now.AddMinutes(5), "5:00"));
        await Assert.That(hidden).Contains("Closes by itself if no call names it.");

        // A window's countdown starts again on a call that names its session and on the user's input in it.
        var windows = Section(html, "windows");

        await Assert.That(windows).Contains("Close this window to let the update go ahead, or it closes by itself if nobody types or clicks in it and no call names it.");
        await Assert.That(windows).Contains(Countdown(Now.AddMinutes(50), "50:00"));

        var conversations = Section(html, "conversations");

        await Assert.That(conversations).Contains("<b>Claude Code in one</b>");
        await Assert.That(conversations).Contains("<p class=\"sub\">Claude Code 2.1.290</p>");
        await Assert.That(conversations).Contains("<b>Codex in two</b>");
        // A ping from a client does not start a conversation's countdown again.
        await Assert.That(conversations).Contains("Each holds the update for 10 min after its app last sent BrowserAI a message.");
        await Assert.That(conversations).Contains(Countdown(Now.AddMinutes(8), "8:00"));
        await Assert.That(conversations).Contains(PageContent.Text("An app's automatic check of the connection does not count."));
        await Assert.That(conversations).Contains("Holds the update until its countdown runs out. A message from its app starts the countdown again.");
        await Assert.That(conversations).Contains(PageContent.Text(PageWords.Reconnect(RelayReconnect.McpReconnect, KnownClients.ClaudeCode)));
        await Assert.That(conversations).Contains("Idle: it no longer holds the update.");
        await Assert.That(conversations).Contains(PageContent.Text(PageWords.Reconnect(RelayReconnect.NewConversation, KnownClients.Codex)));
        await Assert.That(conversations).Contains("A call is running now, so it holds the update.");
        await Assert.That(conversations).Contains(PageContent.Text(PageWords.Reconnect(RelayReconnect.None, KnownClients.ClaudeCode)));
        await Assert.That(conversations).DoesNotContain("agent");

        var install = Section(html, "install-now");

        foreach (var effect in UpdatePageContent.InstallNowEffects("1.2.0"))
        {
            await Assert.That(install).Contains(PageContent.Text(effect));
        }

        await Assert.That(install).Contains("data-action=\"install-now\" data-version=\"1.2.0\">Install BrowserAI 1.2.0 now</button>");
        await Assert.That(html.Split("data-action=\"install-now\"").Length - 1).IsEqualTo(2).Because("one at the countdown and one after what it does");
    }

    /// <summary>
    /// Each conversation is named as the user sees it, with its app under it. The tabs of one VS Code window stand
    /// together where the first of them is.
    /// </summary>
    /// <remarks>Two windows on one folder are two groups with the same label, as they are on the screen.</remarks>
    [Test]
    public async Task EachConversationIsNamedAsThePersonSeesItAndAWindowsTabsAreListedTogether()
    {
        var window = new ClientWindow("1200-134360600000000000", @"C:\Source\BrowserAI");
        var second = new ClientWindow("1300-134360600000000001", @"C:\Source\BrowserAI");

        static HoldingRelay claude(string folder, RelayReconnect reconnect, string id, ConversationName name, ClientWindow? window) =>
            new("claude-code 2.1.296", folder, Now.AddMinutes(8), CallInFlight: false, reconnect, id, name, window)
            {
                ClientName = KnownClients.ClaudeCode,
                ClientVersion = "2.1.296",
            };

        var holds = new UpdateHoldSnapshot(Now, UpdateHoldState.Held, "1.2.0", [], [],
        [
            claude(@"C:\Source\BrowserAI", RelayReconnect.None, "s1", new ConversationName("Fix the <login> bug", IsTitle: true), window),
            claude(@"C:\Source\one", RelayReconnect.McpReconnect, "s2", new ConversationName("Claude Code in one", IsTitle: false), null),
            claude(@"C:\Source\BrowserAI", RelayReconnect.None, "s3", new ConversationName("unnamed conversation in BrowserAI", IsTitle: false), window),
            claude(@"C:\Source\BrowserAI", RelayReconnect.None, "s4", new ConversationName("Second window", IsTitle: true), second),
            new HoldingRelay("someclient 1", null, Now.AddMinutes(8), CallInFlight: false, RelayReconnect.Unknown) { ClientName = "someclient", ClientVersion = "1" },
        ]);

        var conversations = Section(Render(holds), "conversations");

        var first = conversations.IndexOf("<b>" + PageContent.Text("\"Fix the <login> bug\"") + "</b>", StringComparison.Ordinal);
        var unnamedTab = conversations.IndexOf("<b>unnamed conversation in BrowserAI</b>", StringComparison.Ordinal);
        var terminal = conversations.IndexOf("<b>Claude Code in one</b>", StringComparison.Ordinal);
        var secondWindow = conversations.IndexOf("<b>" + PageContent.Text("\"Second window\"") + "</b>", StringComparison.Ordinal);
        var stranger = conversations.IndexOf("<b>someclient</b>", StringComparison.Ordinal);

        await Assert.That(new[] { first, unnamedTab, terminal, secondWindow, stranger }.All(at => at >= 0)).IsTrue().Because(conversations);

        // The first window's two tabs, where the first of them stands; then the terminal; then the second window; then
        // the app without a record.
        await Assert.That(conversations.IndexOf("VS Code window on BrowserAI", StringComparison.Ordinal)).IsLessThan(first);
        await Assert.That(first).IsLessThan(unnamedTab);
        await Assert.That(unnamedTab).IsLessThan(terminal);
        await Assert.That(terminal).IsLessThan(secondWindow);
        await Assert.That(secondWindow).IsLessThan(stranger);
        await Assert.That(conversations.Split("VS Code window on BrowserAI").Length - 1).IsEqualTo(2).Because("two windows on one folder are two groups");

        // Each with its app, by the app's own name.
        await Assert.That(conversations.Split("<p class=\"sub\">Claude Code 2.1.296</p>").Length - 1).IsEqualTo(4);
        await Assert.That(conversations).DoesNotContain("claude-code");

        // A renamed conversation is a new state for an open tab.
        var renamed = holds with { Relays = [.. holds.Relays.Select(relay => relay.Conversation is "s1" ? relay with { Label = new ConversationName("Renamed", IsTitle: true) } : relay)] };

        await Assert.That(UpdatePageContent.Signature(renamed, Now)).IsNotEqualTo(UpdatePageContent.Signature(holds, Now));
    }

    /// <summary>
    /// An app has the same name on the update page and on the conversations page. One that gave no name is an unnamed
    /// app, without its version, which tells a person nothing.
    /// </summary>
    [Test]
    [Arguments("claude-code", "2.1.296", "Claude Code 2.1.296")]
    [Arguments("claude-code", null, "Claude Code")]
    [Arguments("codex-mcp-client", "0.165.0", "Codex 0.165.0")]
    [Arguments("dsh-mcp-client", "0.0.1", "DeepSeek Harness")]
    [Arguments("dsh-mcp-probe", "0.0.1", "DeepSeek Harness")]
    [Arguments("someclient", "1", "someclient 1")]
    [Arguments(null, "2.1.296", PageWords.UnnamedApp)]
    [Arguments(null, null, PageWords.UnnamedApp)]
    public async Task AnAppIsCalledTheSameOnTheUpdatePageAndTheConversationsPage(string? name, string? version, string expected)
    {
        var relay = new HoldingRelay(ClientNames.Of(name, version), @"C:\project", Now.AddMinutes(8), CallInFlight: false, RelayReconnect.Unknown)
        {
            ClientName = name,
            ClientVersion = version,
        };

        var update = Section(Render(new UpdateHoldSnapshot(Now, UpdateHoldState.Held, "1.2.0", [], [], [relay])), "conversations");

        await Assert.That(update).Contains("<p class=\"sub\">" + PageContent.Text(expected) + "</p>").Because(update);
        await Assert.That(PageWords.AppWithVersion(name, version)).IsEqualTo(expected);

        var snapshot = PageBoardTests.Snapshot([], [PageBoardTests.Connection(301) with { ClientName = name, ClientVersion = version, Folder = @"C:\project" }]);

        var conversations = PageContent.Fragment(new PageView(Facts(), snapshot, null), PageKind.Sessions, 1, Occasion.Ordinary, Now);
        var list = conversations[conversations.IndexOf("<div class=\"list-view\">", StringComparison.Ordinal)..];

        await Assert.That(list).Contains(PageContent.Text(expected)).Because(list);
        // The whole word: an app may call itself someclient.
        await Assert.That(System.Text.RegularExpressions.Regex.IsMatch(list, @"\bclient\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)).IsFalse().Because(list);
    }

    /// <summary>
    /// DeepSeek Harness, whose one connection serves the whole app, is called by its own name everywhere, and no page
    /// promises that it reconnects.
    /// </summary>
    /// <remarks>
    /// It tries to reconnect ten times in about two and a half minutes. That was read in its code and not measured, so
    /// the update counts it among the apps that may need a reconnect.
    /// </remarks>
    [Test]
    public async Task DeepSeekHarnessIsCalledByItsNameAndIsPromisedNoReconnect()
    {
        const string Folder = @"C:\someone\.dsh\profiles\desktop";
        const string Tries = "After an update it tries to reconnect by itself for about two and a half minutes. If BrowserAI is not back in it by then, restart DeepSeek Harness.";

        var name = (await ConversationReader.Files.ReadAsync(KnownClients.DeepSeekHarness, facts: null, clientPid: 301, threadId: null, Folder, new ConversationMemo())).Name;
        var relay = Relay(KnownClients.DeepSeekHarness, "0.0.1", Folder, Now.AddMinutes(8), callInFlight: false, ClientRecognition.Reconnect(KnownClients.DeepSeekHarness, null, null));

        await Assert.That(name).IsEqualTo(new ConversationName("DeepSeek Harness", IsTitle: false));

        // The update page, with the name the background read and without one.
        foreach (var held in new[] { relay with { Label = name }, relay })
        {
            var update = Section(Render(new UpdateHoldSnapshot(Now, UpdateHoldState.Held, "1.2.0", [], [], [held])), "conversations");

            await Assert.That(update).Contains("<b>DeepSeek Harness</b>");
            await Assert.That(update).Contains("<p class=\"sub\">DeepSeek Harness</p>");
            await Assert.That(update).Contains("<p class=\"sub warning\">" + PageContent.Text(Tries) + "</p>");
        }

        // The conversations page: the map's card, the list's card with its badge, and the panel.
        var snapshot = PageBoardTests.Snapshot([], [PageBoardTests.Connection(301) with { ClientName = KnownClients.DeepSeekHarness, ClientVersion = "0.0.1", Folder = Folder }]);

        var html = PageContent.Fragment(new PageView(Facts(), snapshot, null), PageKind.Sessions, 1, Occasion.Ordinary, Now);

        await Assert.That(html).Contains("<span class=\"app named\" aria-hidden=\"true\">DH</span><div><h3>DeepSeek Harness</h3>");
        await Assert.That(html).Contains("<b>DeepSeek Harness</b><small>Every chat in it</small>");
        await Assert.That(html).Contains("Every chat in DeepSeek Harness. They share one connection, so BrowserAI cannot tell them apart.");
        await Assert.That(html.Split(PageContent.Text(Tries)).Length - 1).IsEqualTo(2).Because("on the card and on the panel");
        await Assert.That(html).DoesNotContain(KnownClients.DeepSeekHarness);
        await Assert.That(html).DoesNotContain("0.0.1");
        await Assert.That(html).DoesNotContain("DeepSeek Harness in ");
        // Neither the card nor the panel names the folder it runs in.
        await Assert.That(html).DoesNotContain(PageContent.Text(Folder));
        await Assert.That(html).DoesNotContain("<dt>Folder</dt>");

        // The notification, which has room for one clause.
        await Assert.That(UpdateToastContent.Reconnects(new UpdateHoldSnapshot(Now, UpdateHoldState.Held, "1.2.0", [], [], [relay with { Label = name }])))
            .IsEqualTo("After the update: DeepSeek Harness may need a reconnect.");

        // And what installing now does.
        await Assert.That(string.Join('\n', UpdatePageContent.InstallNowEffects("1.2.0")))
            .Contains("DeepSeek Harness tries to reconnect by itself for about two and a half minutes; if BrowserAI is not back in it by then, restart it.")
            .And.Contains("gets up to a minute to save what is open in it")
            .And.Contains("When one is still closing after 15 minutes, it installs nothing");
    }

    /// <summary>
    /// A session that keeps the update waiting without a browser open is called that, on the update page and on the
    /// home, and counts down with the rest.
    /// </summary>
    /// <remarks>
    /// A session opened with a visible window has none before its first browser call and after its browser has ended. As
    /// a window, the page would ask the user to close something that is not on the screen.
    /// </remarks>
    [Test]
    public async Task ASessionThatHoldsTheUpdateWithNoBrowserOpenIsCalledThat()
    {
        var empty = new UpdateHoldSnapshot(Now, UpdateHoldState.Held, "1.2.0", [], [], []);
        var never = empty with { SessionsWithNoBrowser = [new HoldingSession(@"C:\w", "fills in a form", null)] };
        var page = Render(never);

        await Assert.That(page).Contains("<b>Waiting for a session</b>");
        await Assert.That(page).Contains(PageContent.Text("A session set never to close holds the update. It installs once an agent closes that session and nothing else uses BrowserAI."));
        await Assert.That(Section(page, "windows")).Contains("No window is open.");
        await Assert.That(Section(page, "hidden")).Contains("No hidden browser is open.");
        await Assert.That(Section(page, "no-browser")).Contains("<b>w</b><p class=\"sub\">fills in a form</p>");
        await Assert.That(Section(page, "no-browser")).Contains(PageContent.Text("No browser is open in it, and it is set never to close: an agent has to close it."));
        await Assert.That(Section(page, "no-browser")).Contains("Never closes");

        var home = Home(never);

        await Assert.That(home).Contains("A session keeps the update waiting");
        await Assert.That(home).Contains(PageContent.Text("Update 1.2.0 installs once an agent closes that session and nothing else uses BrowserAI. The session is set never to close by itself."));
        await Assert.That(home).Contains("Held by 1 session with no browser open.");
        await Assert.That(home).Contains("<p class=\"big\">1.2.0 is waiting</p>");

        // With a countdown it can be the longest wait like any other, and needs nobody.
        var counting = empty with
        {
            HiddenSessions = [new HoldingSession(@"C:\h", null, Now.AddMinutes(3))],
            SessionsWithNoBrowser = [new HoldingSession(@"C:\w", null, Now.AddMinutes(5)), new HoldingSession(@"C:\x", null, Now.AddMinutes(4))],
        };

        var counted = Render(counting);

        await Assert.That(counted).Contains($"<div class=\"clock\">{Countdown(Now.AddMinutes(5), "5:00")}</div>");
        await Assert.That(Section(counted, "no-browser")).Contains(PageContent.Text("No browser is open in it. It stops holding the update when its countdown runs out, if no call names it."));
        await Assert.That(Section(counted, "no-browser")).Contains(Countdown(Now.AddMinutes(4), "4:00"));
        await Assert.That(Home(counting)).DoesNotContain("keeps the update waiting");
        await Assert.That(OverviewContent.HeldBy(counting, Now)).IsEqualTo("Held by 1 hidden browser and 2 sessions with no browser open.");

        // An open tab hears of one that comes or goes, and a page without one has no such card.
        await Assert.That(UpdatePageContent.Signature(never, Now)).IsNotEqualTo(UpdatePageContent.Signature(empty, Now));
        await Assert.That(Section(Render(Held()), "no-browser")).IsEmpty();
    }

    /// <summary>
    /// Where a window or a session is set never to close, the home says that something else may keep the update waiting
    /// as well.
    /// </summary>
    [Test]
    public async Task TheHomePromisesNoInstallThatSomethingElseCanStillHoldBack()
    {
        var empty = new UpdateHoldSnapshot(Now, UpdateHoldState.Held, "1.2.0", [], [], []);

        await Assert.That(Home(empty with { VisibleWindows = [new HoldingSession(@"C:\w", null, null)] }))
            .Contains(PageContent.Text("Update 1.2.0 installs once you close that window and nothing else uses BrowserAI. The window is set never to close by itself."));
        await Assert.That(Home(empty with { HiddenSessions = [new HoldingSession(@"C:\h", null, null)] }))
            .Contains(PageContent.Text("Update 1.2.0 installs once an agent closes that session and nothing else uses BrowserAI. The session is set never to close by itself."));
    }

    /// <summary>
    /// Where no countdown decides the wait, the page says what it waits for. A session or a window set never to close
    /// says so in the place of its countdown.
    /// </summary>
    [Test]
    public async Task AWaitNoCountdownLeadsSaysWhatItWaitsFor()
    {
        var empty = new UpdateHoldSnapshot(Now, UpdateHoldState.Held, "1.2.0", [], [], []);

        var window = Render(empty with { VisibleWindows = [new HoldingSession(@"C:\w", null, null)] });

        await Assert.That(window).Contains("<b>Waiting for a window</b>");
        await Assert.That(window).Contains(PageContent.Text("A window set never to close by itself holds the update. It installs once you close that window and nothing else uses BrowserAI."));
        await Assert.That(Section(window, "windows")).Contains("Never closes");
        await Assert.That(Section(window, "windows")).Contains("Set never to close by itself. Close this window to let the update go ahead.");
        await Assert.That(Section(window, "windows")).Contains("No purpose recorded");

        var session = Render(empty with { HiddenSessions = [new HoldingSession(@"C:\h", null, null)] });

        await Assert.That(session).Contains(PageContent.Text("A hidden browser set never to close by itself holds the update. It installs once an agent closes that session and nothing else uses BrowserAI."));
        await Assert.That(Section(session, "hidden")).Contains(PageContent.Text("Set never to close: an agent has to close it."));

        var call = Render(empty with { Relays = [new HoldingRelay("Codex", null, Now.AddMinutes(-1), CallInFlight: true, RelayReconnect.NewConversation)] });

        await Assert.That(call).Contains(PageContent.Text("Every countdown has run out, and a call is still running: it installs once that call has finished."));

        var closing = Render(empty with { HiddenSessions = [new HoldingSession(@"C:\h", null, Now.AddSeconds(-1))] });

        await Assert.That(closing).Contains(PageContent.Text("Every countdown has run out: it installs once the last browser has closed."));
        // A PC that slept wakes past the countdown, and a call can still come before the browser begins to close.
        await Assert.That(closing).Contains("<b>Waiting for the last browser</b>").And.DoesNotContain("Closing the last browser").And.DoesNotContain("Closing now");
        await Assert.That(Section(closing, "hidden")).Contains("Countdown over");
        await Assert.That(Section(closing, "hidden")).Contains("BrowserAI closes it by itself. There is nothing you have to do.").And.DoesNotContain("Closes by itself if no call names it");

        // A session can be closed before a browser call opened a window in it.
        var closingWindow = Render(empty with { VisibleWindows = [new HoldingSession(@"C:\w", null, Now)] });

        await Assert.That(Section(closingWindow, "windows")).Contains("BrowserAI closes it by itself. There is nothing you have to do.").And.DoesNotContain("Close this window");

        var nothing = Render(empty);

        // A conversation that does not answer puts the install off, and the page cannot tell that this is the case.
        var asks = PageContent.Text("Nothing uses BrowserAI now: it installs once every conversation has confirmed that. When one does not answer, BrowserAI asks again after its next check for an update.");

        await Assert.That(nothing).Contains("<b>Ready to install</b>").And.Contains(asks).And.DoesNotContain("in a moment");
        await Assert.That(Home(empty)).Contains(asks).And.DoesNotContain("in a moment");
        await Assert.That(Section(nothing, "hidden")).Contains("No hidden browser is open.");
        await Assert.That(Section(nothing, "windows")).Contains("No window is open.");
        await Assert.That(Section(nothing, "conversations")).Contains("No conversation is connected.");
    }

    /// <summary>
    /// The page says that nothing waits, that this BrowserAI is not installed, that the update is installing, or that
    /// reading what keeps it waiting failed, and offers no button in any of these.
    /// </summary>
    [Test]
    public async Task ThePageSaysWhenNothingWaitsWhenItIsInstallingAndWhenTheReadFailed()
    {
        var none = Render(UpdateHoldSnapshot.Nothing(Now));

        await Assert.That(none).Contains("<h1 class=\"page-title\">No update is waiting</h1>");
        await Assert.That(none).Contains("<p class=\"lede\">BrowserAI 9.0.0 is installed.</p>");
        await Assert.That(none).Contains("When an update waits");
        await Assert.That(none).Contains("This page shows what is still using BrowserAI, with a countdown for each, and a button to install it now.");
        await Assert.That(none).DoesNotContain("data-action=\"install-now\"");

        var uninstalled = Render(UpdateHoldSnapshot.Nothing(Now), installed: false);

        await Assert.That(uninstalled).Contains("<p class=\"lede\">This BrowserAI is not installed, so there is nothing to update.</p>");
        await Assert.That(uninstalled).DoesNotContain("is installed.</p>");

        var installing = Render(new UpdateHoldSnapshot(Now, UpdateHoldState.Installing, "1.2.0", [], [], []));

        await Assert.That(installing).Contains("<h1 class=\"page-title\">Update 1.2.0 is installing</h1>");
        await Assert.That(installing).Contains("<p class=\"lede\">This page stops when BrowserAI closes. A notification says when the update is installed.</p>");
        await Assert.That(installing).DoesNotContain("data-action=\"install-now\"");

        var unread = Render(null);

        await Assert.That(unread).Contains("<p>BrowserAI could not read what holds an update. Its log, in <code>C:\\data\\logs</code>, says why.</p>");
        await Assert.That(unread).DoesNotContain("does not report");
        await Assert.That(unread).DoesNotContain("data-action=\"install-now\"");
    }

    /// <summary>A waiting or installing update always has a version, so no page needs words for one without.</summary>
    [Test]
    public async Task AHeldOrInstallingUpdateAlwaysNamesItsVersion()
    {
        _ = Assert.Throws<ArgumentException>(() => _ = new UpdateHoldSnapshot(Now, UpdateHoldState.Held, null, [], [], []));
        _ = Assert.Throws<ArgumentException>(() => _ = new UpdateHoldSnapshot(Now, UpdateHoldState.Installing, null, [], [], []));
        _ = Assert.Throws<ArgumentException>(() => _ = new UpdateHoldSnapshot(Now, UpdateHoldState.Held, string.Empty, [], [], []));

        await Assert.That(UpdateHoldSnapshot.Nothing(Now).Version).IsNull();
    }

    [Test]
    public async Task WhatInstallingNowDoesNamesTheVersionThatInstalls()
    {
        var said = Section(Render(Held()), "install-now");

        await Assert.That(said).Contains("A notification says when 1.2.0 is installed.");
        await Assert.That(said).Contains("Claude Code in VS Code reconnects by itself; in a terminal, run /mcp there, choose BrowserAI, then Reconnect.");
        await Assert.That(said).DoesNotContain("new version");
    }

    /// <summary>
    /// The update page and the home say that the last try to install failed, when that was, and why where BrowserAI
    /// knows it. Without this, the page would only show the countdown to the next try.
    /// </summary>
    [Test]
    public async Task ATryThatFailedIsSaidWithWhenAndWithWhyWhereBrowserAiKnowsIt()
    {
        var said = $"The last try to install 1.2.0, at {PageWords.When(Now, Now)}, failed.";

        // The installer failed after BrowserAI had ended, so only the installer's own log says why.
        var unexplained = Held() with { LastFailure = new FailedUpdateTry("1.2.0", Now, null, @"%LocalAppData%\velopack\velopack_BrowserAI.app.log") };

        await Assert.That(Render(unexplained)).Contains(said);
        await Assert.That(Render(unexplained)).Contains(PageContent.Text("One cause is another program that has a file or folder of BrowserAI's open: close it before the next try."));
        await Assert.That(Render(unexplained)).Contains(@"<code>%LocalAppData%\velopack\velopack_BrowserAI.app.log</code>");
        await Assert.That(Home(unexplained)).Contains(said);

        // The installer could not be started, which BrowserAI does know, and the package is gone.
        var explained = UpdateHoldSnapshot.Nothing(Now) with { LastFailure = unexplained.LastFailure with { Why = "Update.exe is missing." } };
        var why = said + " BrowserAI could not start the installer: Update.exe is missing.";

        await Assert.That(Render(explained)).Contains(why + " It downloads the update again when it next checks.</p>");
        await Assert.That(Home(explained)).Contains(why + "</p>");

        await Assert.That(Render(Held())).DoesNotContain("The last try");
        await Assert.That(Home(Held())).DoesNotContain("The last try");

        // An open tab hears of it, and the time gets a date once that day is over.
        await Assert.That(UpdatePageContent.Signature(unexplained, Now)).IsNotEqualTo(UpdatePageContent.Signature(Held(), Now));
        await Assert.That(UpdatePageContent.Signature(explained, Now.AddDays(1))).IsNotEqualTo(UpdatePageContent.Signature(explained, Now));
    }

    /// <summary>
    /// The update page and the home name the program that keeps an update from being installed, what it has open, and
    /// when BrowserAI looks again. Once that moment has come they say nothing of it.
    /// </summary>
    [Test]
    public async Task AProgramInTheWayIsNamedWithWhatItHasOpenAndWhenBrowserAiLooksAgain()
    {
        var again = Now.AddMinutes(10);
        var blocked = new UpdateHoldSnapshot(Now, UpdateHoldState.Held, "1.2.0", [], [], []) { InTheWay = new UpdateObstacle(new ProgramInTheWay("cmd.exe", @"C:\app\current\R&D"), again) };
        const string Said = @"cmd.exe has C:\app\current\R&amp;D open, so the update cannot be installed now, and nothing was closed for it. Close it there before BrowserAI looks again.";

        await Assert.That(Render(blocked)).Contains(Said);
        await Assert.That(Render(blocked)).Contains("Looks again at about " + PageWords.Clock(again));
        await Assert.That(Home(blocked)).Contains(Said);
        await Assert.That(Home(blocked)).Contains("1.2.0 is waiting");
        await Assert.That(Home(blocked)).Contains("BrowserAI looks again in ");

        // With something that counts on for longer, the page says both.
        var held = Held() with { InTheWay = blocked.InTheWay };

        await Assert.That(held.WaitAt(Now)).IsEqualTo(new UpdateWaitReading(UpdateWait.Counting, Now.AddMinutes(50)));
        await Assert.That(Render(held)).Contains(Said);

        await Assert.That(Render(Held())).DoesNotContain("in-the-way");
        await Assert.That(Home(Held())).DoesNotContain("in-the-way");
        await Assert.That(UpdatePageContent.InTheWaySentence(blocked, again)).IsNull();
        await Assert.That(blocked.WaitAt(again)).IsEqualTo(new UpdateWaitReading(UpdateWait.NothingHolds, null));

        // An open tab hears of it, and of another program in its place.
        var other = blocked with { InTheWay = blocked.InTheWay with { By = new ProgramInTheWay("pwsh.exe", @"C:\app\current") } };

        await Assert.That(UpdatePageContent.Signature(blocked, Now)).IsNotEqualTo(UpdatePageContent.Signature(blocked with { InTheWay = null }, Now));
        await Assert.That(UpdatePageContent.Signature(blocked, Now)).IsNotEqualTo(UpdatePageContent.Signature(other, Now));

        // A session in the program folder is named the same way, and a look that did not finish says so.
        var session = blocked with { InTheWay = new UpdateObstacle(null, again, @"C:\app\current\R&D") };
        var unfinished = blocked with { InTheWay = new UpdateObstacle(null, again) };

        await Assert.That(Render(session)).Contains(@"The session in C:\app\current\R&amp;D is inside BrowserAI&#x27;s own program folder, and installing the update would delete it.");
        await Assert.That(Render(session)).Contains("Move that folder to another place once its browser is closed and the conversation that used it has ended, or have an agent destroy the session.");
        await Assert.That(Home(unfinished)).Contains("BrowserAI could not find out whether another program is in the way");
    }

    /// <summary>
    /// The update page's button asks the background to install now. A refusal is a sentence on the page. An install that
    /// started is told to every tab once, by the background when it stops.
    /// </summary>
    /// <remarks>
    /// The page must not say it as well: both sentences would be sent at the same moment, and only the background's says
    /// how to get the page back. The install is held until the page has shown its note, because a tab gets the newest
    /// state only, and a note that is gone before the page is drawn is on none.
    /// </remarks>
    [Test]
    public async Task TheUpdatePageIsServedAndItsButtonAsksTheBackgroundToInstallNow()
    {
        var holds = new ScriptedHolds(Held()) { Answer = "An agent's call is still running, so nothing was installed." };

        await using var rig = await PageRig.CreateAsync(holds: holds);

        var address = await rig.HandOutAsync(PageKind.Update);

        await Assert.That(address).Contains("update?tab=1");

        var page = await PageRig.GetAsync(address);

        await Assert.That(page.Status).IsEqualTo(200).Because(page.Raw);
        await Assert.That(page.Body).Contains("<title>Update - BrowserAI</title>");
        await Assert.That(page.Body).Contains("data-page=\"update\"");
        await Assert.That(page.Body).Contains(PageBoardTests.Crumbs(1));
        await Assert.That(page.Body).Contains("<span aria-current=\"page\">Update</span>");
        await Assert.That(page.Body).Contains("data-action=\"install-now\" data-version=\"1.2.0\"");

        using var stream = await rig.StreamAsync(rig.Gate.Root, 1, "update");

        var refused = await rig.ActAsync("""{"action":"install-now","version":"1.2.0"}""");

        await Assert.That(refused.Status).IsEqualTo(204);
        await Assert.That(await StateContainingAsync(stream, "An agent&#x27;s call is still running, so nothing was installed.")).IsNotNull();
        await Assert.That(string.Join(",", holds.Asked)).IsEqualTo("1.2.0");

        var install = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        holds.Later = install;
        _ = await rig.ActAsync("""{"action":"install-now","version":"1.2.0"}""");

        // The page's own note while the request runs, then a new state once the background has the install, and nothing
        // from the page to the tabs.
        await Assert.That(await StateContainingAsync(stream, "Installing BrowserAI 1.2.0: first a look whether another program is in its way, then every browser closes and every conversation is disconnected.")).IsNotNull();

        install.SetResult(null);

        var handedOver = await stream.NextAsync();

        await Assert.That(handedOver?.Name).IsEqualTo(PageEvents.State).Because("the page tells no tab the install has started: the background's stop does");
        await Assert.That(string.Join(",", holds.Asked)).IsEqualTo("1.2.0,1.2.0");

        // The one sentence is the background's, from Program.Background. A build that is not installed is not sent to the
        // Start Menu, which would start another BrowserAI.
        const string Stopped = "BrowserAI is installing an update, so this page has stopped. When a notification says the update is installed, open BrowserAI from the Start Menu again.";

        await Assert.That(Program.StopSentence(BrowserAI.Background.BackgroundState.Updating, @"C:\install")).IsEqualTo(Stopped);
        await Assert.That(Program.StopSentence(BrowserAI.Background.BackgroundState.Stopping, @"C:\install"))
            .IsEqualTo("BrowserAI's background has stopped, so this page has stopped. Open BrowserAI from the Start Menu to start it again.");
        await Assert.That(Program.StopSentence(BrowserAI.Background.BackgroundState.Stopping, null))
            .IsEqualTo("BrowserAI's background has stopped, so this page has stopped.");

        rig.Page.Tell(Stopped);

        var closing = await stream.NextNamedAsync(PageEvents.Closing);

        await Assert.That(closing).IsNotNull();
        await Assert.That(closing!.Member("sentence")).IsEqualTo(Stopped);
    }

    /// <summary>
    /// The card of the lower button says why its click was refused, because the top of the page can be out of sight there.
    /// A screen reader reads the sentence out once, and both folds of the details keep an id of their own.
    /// </summary>
    [Test]
    public async Task TheCardOfTheLowerButtonSaysWhyItsClickWasRefusedToo()
    {
        const string Refused = "BrowserAI 1.2.0 was not installed.";
        const string Why = "The disk is full.";

        static string render(PageNote? note) =>
            UpdatePageContent.Render(new PageView(Facts(), SessionsSnapshot.Empty, note, Holds: Held()) { Now = Now }, Now);

        var html = render(new PageNote(Refused, Why));
        var card = Section(html, "install-now");

        await Assert.That(card).Contains($"<p>{Refused}</p>").Because(card);
        await Assert.That(card).Contains($"<pre>{Why}</pre>");
        await Assert.That(html.Split($"<p>{Refused}</p>").Length - 1).IsEqualTo(2);
        await Assert.That(html.Split("role=\"status\"").Length - 1).IsEqualTo(1);
        await Assert.That(html.Split("id=\"d-note\"").Length - 1).IsEqualTo(1);
        await Assert.That(render(null)).DoesNotContain("note said");
    }

    /// <summary>
    /// A newer version can arrive while the install of the one before it still looks for a program in its way. A click for
    /// the newer one is refused then, and its tab says so. It works once the first install has ended.
    /// </summary>
    [Test]
    public async Task AClickForANewerVersionIsNotTakenForTheInstallThatRuns()
    {
        const string Refused = "The update waiting is 1.3.0, not 1.2.0, so nothing was installed.";

        var first = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var holds = new ScriptedHolds(Held()) { Later = first };

        await using var rig = await PageRig.CreateAsync(holds: holds);

        _ = await rig.HandOutAsync(PageKind.Update);

        using var stream = await rig.StreamAsync(rig.Gate.Root, 1, "update");

        await Assert.That(await pressedAsync("1.2.0")).IsEqualTo(204);
        await Assert.That(await pressedAsync("1.2.0")).IsEqualTo(204).Because("this is the install that runs");
        await Assert.That(await pressedAsync("1.3.0")).IsEqualTo(404).Because("nothing would remember this click");

        first.SetResult(Refused);

        await Assert.That(await StateContainingAsync(stream, Refused)).IsNotNull();

        // Held until the page has shown it: a tab gets the newest state only.
        holds.Later = second;

        await Assert.That(await pressedAsync("1.3.0")).IsEqualTo(204);
        await Assert.That(await StateContainingAsync(stream, "Installing BrowserAI 1.3.0: ")).IsNotNull();

        // The page says so before it asks.
        await Assert.That(await WaitForAsync(() => holds.Asked.Count is 2)).IsTrue();
        await Assert.That(string.Join(",", holds.Asked)).IsEqualTo("1.2.0,1.3.0");

        second.SetResult(null);

        async Task<int> pressedAsync(string version) =>
            (await rig.ActAsync($$"""{"action":"install-now","version":"{{version}}"}""")).Status;
    }

    /// <summary>
    /// Every tab gets a new state once what keeps the update waiting has changed, which is read once a second.
    /// </summary>
    [Test]
    public async Task ATabIsSentANewStateWhenWhatHoldsTheUpdateChanges()
    {
        var holds = new ScriptedHolds(Held());

        await using var rig = await PageRig.CreateAsync(holds: holds);

        _ = await rig.HandOutAsync(PageKind.Update);

        using var stream = await rig.StreamAsync(rig.Gate.Root, 1, "update");

        // The first state of the stream itself.
        await Assert.That(await StateContainingAsync(stream, "Claude Code 2.1.290")).IsNotNull();

        holds.Snapshot = Held() with
        {
            Relays = [.. Held().Relays, Relay("codex-mcp-client", "0.162.0", @"C:\Source\four", Now.AddMinutes(9), callInFlight: false, RelayReconnect.NewConversation)],
        };

        rig.Clock.Advance(PageService.HoldsWatchPeriod);

        var changed = await StateContainingAsync(stream, "Codex 0.162.0");

        await Assert.That(changed).IsNotNull();
        await Assert.That(changed!).Contains("<b>Codex in four</b>");
    }

    /// <summary>
    /// The home's update card says what is waiting and leads to the update page. It never says that no release feed is
    /// set, because the background has one.
    /// </summary>
    [Test]
    public async Task TheHomesUpdateCardSaysWhatTheBackgroundHoldsAndNeverThatNoFeedIsSet()
    {
        const string NoFeed = "No release feed is set for this build";

        var held = Home(Held());

        await Assert.That(held).Contains("<p class=\"big\">1.2.0 is ready</p>");
        await Assert.That(held).Contains("<a id=\"l-update\" class=\"btn primary\" href=\"update?tab=3\">See what holds it</a>");
        await Assert.That(held).DoesNotContain(NoFeed);
        await Assert.That(held).DoesNotContain("data-action=\"check-updates\"");

        var none = Home(UpdateHoldSnapshot.Nothing(Now));

        await Assert.That(none).Contains("<p class=\"big\">No update is waiting</p>");
        await Assert.That(none).DoesNotContain(NoFeed);

        var installing = Home(new UpdateHoldSnapshot(Now, UpdateHoldState.Installing, "1.2.0", [], [], []));

        await Assert.That(installing).Contains("<p class=\"big\">1.2.0 is installing</p>");
        await Assert.That(installing).DoesNotContain(NoFeed);

        // A read that failed is said as one.
        var unread = Home(null);

        await Assert.That(unread).Contains("<p>BrowserAI could not read what holds an update. Its log, in <code>C:\\data\\logs</code>, says why.</p>");
        await Assert.That(unread).DoesNotContain(NoFeed);
    }

    /// <summary>A tab with the home gets a new state when an update starts to wait.</summary>
    [Test]
    public async Task AHomeTabIsSentANewStateWhenAnUpdateBecomesHeld()
    {
        var holds = new ScriptedHolds(UpdateHoldSnapshot.Nothing(Now));

        await using var rig = await PageRig.CreateAsync(holds: holds);

        _ = await rig.HandOutAsync(PageKind.Status);

        using var stream = await rig.StreamAsync(rig.Gate.Root, 1);

        await Assert.That(await StateContainingAsync(stream, "No update is waiting")).IsNotNull();

        holds.Snapshot = Held();
        rig.Clock.Advance(PageService.HoldsWatchPeriod);

        await Assert.That(await StateContainingAsync(stream, "1.2.0 is ready")).IsNotNull();
    }

    /// <summary>The facts of a BrowserAI that is installed, or is not.</summary>
    private static PageFacts Facts(bool installed = true) => new()
    {
        Version = "9.0.0",
        InstallRoot = installed ? @"C:\install" : null,
        DataRoot = @"C:\data",
        LogDirectory = @"C:\data\logs",
        ServerCommand = null,
        ServerRefusal = null,
        RelayHold = RelayConstants.IdleCountdown,
    };

    /// <summary>The home's main part, for tab 3.</summary>
    private static string Home(UpdateHoldSnapshot? holds) =>
        PageContent.Fragment(new PageView(Facts(), SessionsSnapshot.Empty, null, Holds: holds), PageKind.Status, 3, Occasion.Ordinary, Now);

    private static string Render(UpdateHoldSnapshot? holds, bool installed = true) =>
        UpdatePageContent.Render(new PageView(Facts(installed), SessionsSnapshot.Empty, null, Holds: holds) { Now = Now }, Now);

    /// <summary>A countdown as the page writes it.</summary>
    private static string Countdown(DateTimeOffset ends, string text) =>
        string.Create(CultureInfo.InvariantCulture, $"<span class=\"countdown\" data-ends-at=\"{ends.ToUnixTimeMilliseconds()}\">{text}</span>");

    /// <summary>One section of the page, by its id.</summary>
    private static string Section(string html, string id)
    {
        var start = html.IndexOf($"<section id=\"{id}\"", StringComparison.Ordinal);

        return start < 0 ? string.Empty : html[start..html.IndexOf("</section>", start, StringComparison.Ordinal)];
    }

    /// <summary>
    /// A waiting update: a hidden browser that closes in five minutes, a visible window in fifty, a conversation in a
    /// terminal in eight, one of Codex whose countdown has run out, and one of VS Code with a call still running.
    /// </summary>
    private static UpdateHoldSnapshot Held() => new(
        Now,
        UpdateHoldState.Held,
        "1.2.0",
        [new HoldingSession(@"C:\work\hidden", "<b>Reads</b> the release notes", Now.AddMinutes(5))],
        [new HoldingSession(@"C:\work\window", "A form the person fills in", Now.AddMinutes(50))],
        [
            Relay("claude-code", "2.1.290", @"C:\Source\one", Now.AddMinutes(8), callInFlight: false, RelayReconnect.McpReconnect),
            Relay("codex-mcp-client", "0.161.0", @"C:\Source\two", Now.AddMinutes(-1), callInFlight: false, RelayReconnect.NewConversation),
            Relay("claude-code", "2.1.290", @"C:\Source\three", Now.AddMinutes(-2), callInFlight: true, RelayReconnect.None),
        ]);

    /// <summary>A conversation that keeps an update waiting, with its app's own name and version.</summary>
    private static HoldingRelay Relay(string name, string version, string folder, DateTimeOffset idleAt, bool callInFlight, RelayReconnect reconnect) =>
        new(ClientNames.Of(name, version), folder, idleAt, callInFlight, reconnect)
        {
            ClientName = name,
            ClientVersion = version,
        };

    private static async Task<string?> StateContainingAsync(RawEventStream stream, string text)
    {
        while (await stream.NextNamedAsync(PageEvents.State) is { } state)
        {
            var html = state.Member("html");

            if (html.Contains(text, StringComparison.Ordinal) || html.Contains(PageContent.Text(text), StringComparison.Ordinal))
            {
                return html;
            }
        }

        return null;
    }

    /// <summary>What keeps the update waiting, and the answer to an install now, as the test sets them.</summary>
    private sealed class ScriptedHolds(UpdateHoldSnapshot snapshot) : IUpdateHolds
    {
        public UpdateHoldSnapshot Snapshot { get; set; } = snapshot;

        /// <summary>What <see cref="InstallNowAsync"/> answers: <see langword="null"/> once the install started.</summary>
        public string? Answer { get; set; }

        /// <summary>What answers every install in place of <see cref="Answer"/>, once a test ends it.</summary>
        public TaskCompletionSource<string?>? Later { get; set; }

        public ConcurrentQueue<string> Asked { get; } = new();

        public Task<UpdateHoldSnapshot> ReadAsync() => Task.FromResult(Snapshot);

        public UpdateHoldSnapshot ReadCountdown() => Snapshot;

        public Task<string?> InstallNowAsync(string version, CancellationToken cancellationToken)
        {
            Asked.Enqueue(version);
            return Later?.Task ?? Task.FromResult(Answer);
        }
    }
}
