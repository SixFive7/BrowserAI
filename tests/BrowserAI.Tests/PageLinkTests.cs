// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Net;
using System.Text.RegularExpressions;
using BrowserAI.App.Page;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The page's folder links: how a folder button is drawn as a link with the page's token, how the background answers one, and what the page says about them.
/// </summary>
/// <remarks>
/// Nothing here registers a scheme or opens a folder. What Windows starts at a click is in
/// <see cref="LinkStartTests"/>, and what a real browser draws is in <see cref="PageBrowserTests"/>.
/// </remarks>
internal sealed partial class PageLinkTests
{
    /// <summary>The test pack's scheme, never the shipping one.</summary>
    private const string Scheme = "browserai-test";

    [Test]
    public async Task AFolderButtonIsALinkCarryingThePagesTokenWhereTheInstallRegisteredAScheme()
    {
        await using var rig = await PageRig.CreateAsync(
            registration: new FakeRegistration { State = DashboardTests.Apps() },
            facts: facts => facts with { LinkScheme = Scheme });

        rig.Sessions.Snapshot = DashboardTests.Busy();

        var home = await PageRig.GetAsync(await rig.HandOutAsync());
        var token = rig.Gate.Token;

        await Assert.That(home.Status).IsEqualTo(200).Because(home.Raw);
        await Assert.That(home.Body).Contains(
            $"<a id=\"b-open-folder-data\" class=\"btn\" href=\"{Scheme}:open-folder?folder=data&amp;t={token}\" data-link=\"open-folder\">");
        await Assert.That(home.Body).Contains($"href=\"{Scheme}:open-folder?folder=install&amp;t={token}\"");
        await Assert.That(home.Body).Contains($"href=\"{Scheme}:open-folder?folder=logs&amp;t={token}\"");
        await Assert.That(home.Body).DoesNotContain("data-action=\"open-folder\"");

        // The page's script puts this line under the first link.
        await Assert.That(home.Body).Contains($"data-link-hint=\"{PageContent.Text(PageContent.LinkHint)}\"");

        // A session's folder is named by its opaque id, never by its path.
        var conversations = await PageRig.GetAsync(rig.Root + "sessions?tab=1");
        var checkout = CensusPageSessions.IdOf(DashboardTests.CheckoutRounding);

        await Assert.That(conversations.Body).Contains($"href=\"{Scheme}:open-session?session={checkout}&amp;t={token}\"");
        await Assert.That(conversations.Body).DoesNotContain("data-action=\"open-session\"");

        foreach (var body in new[] { home.Body, conversations.Body })
        {
            foreach (var href in Hrefs().Matches(body).Select(match => WebUtility.HtmlDecode(match.Groups["href"].Value)).Where(href => href.StartsWith(Scheme + ":", StringComparison.Ordinal)))
            {
                await Assert.That(PageLinks.Parse(href, Scheme)?.Token).IsEqualTo(token).Because(href);
            }
        }

        // A build that registered no scheme draws buttons that post their action.
        await using var bare = await PageRig.CreateAsync();

        var plain = await PageRig.GetAsync(await bare.HandOutAsync());

        await Assert.That(plain.Body).Contains("<button type=\"button\" id=\"b-open-folder-data\" class=\"btn\" data-action=\"open-folder\" data-folder=\"data\">");
        await Assert.That(plain.Body).DoesNotContain("data-link-hint");
        await Assert.That(plain.Body).DoesNotContain("data-link=");
    }

    [Test]
    public async Task ALinkIsReadOnlyInTheShapeThePageDrawsIt()
    {
        var token = PageGate.NewToken();

        (string Link, LinkVerb? Expected)[] table =
        [
            ($"{Scheme}:open-folder?folder=data&t={token}", LinkVerb.OpenFolder),
            ($"{Scheme}://open-folder/?folder=logs&t={token}", LinkVerb.OpenFolder),
            ($"BROWSERAI-TEST:open-session?session=0123456789abcdef&t={token}", LinkVerb.OpenSession),
            ($"browserai:open-folder?folder=data&t={token}", null),
            ($"{Scheme}:open-folder?folder=data", null),
            ($"{Scheme}:open-folder?folder=data&t=", null),
            ($"{Scheme}:open-folder?folder=data&t={token}&extra=1", null),
            ($"{Scheme}:open-folder?folder=data&folder=logs&t={token}", null),
            ($"{Scheme}:open-folder?folder=C:\\Windows&t={token}", null),
            ($"{Scheme}:open-folder?folder=..%5C..&t={token}", null),
            ($"{Scheme}:delete?folder=data&t={token}", null),
            ($"{Scheme}:pick?action=register-in-project&client=codex&t={token}", null),
            ($"{Scheme}:open-folder?folder={new string('x', 600)}&t={token}", null),
            (string.Empty, null),
            ("https://example.com/", null),
        ];

        foreach (var (link, expected) in table)
        {
            var ask = PageLinks.Parse(link, Scheme);

            await Assert.That(ask?.Verb).IsEqualTo(expected).Because(link.Length > 120 ? link[..120] : link);

            if (expected is not null)
            {
                await Assert.That(ask!.Token).IsEqualTo(token);
            }
        }
    }

    /// <summary>
    /// A link opens one of BrowserAI's own folders, named the way the page names it, and only with
    /// the token of the listener that is up now.
    /// </summary>
    [Test]
    public async Task ALinkWithThePagesTokenOpensOnlyBrowserAisOwnFolders()
    {
        await using var rig = await PageRig.CreateAsync(facts: facts => facts with { LinkScheme = Scheme });

        rig.Sessions.Snapshot = DashboardTests.Busy();

        // Before any listener there is no page a link could be from.
        await Assert.That(await rig.Page.LinkAsync(new LinkAsk(LinkVerb.OpenFolder, PageGate.NewToken(), Folder: "data"))).IsTypeOf<LinkAnswer.Refused>();

        _ = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Sessions));

        var token = rig.Gate.Token;

        foreach (var (folder, expected) in new[] { ("install", rig.Facts.InstallRoot!), ("data", rig.Facts.DataRoot), ("logs", rig.Facts.LogDirectory) })
        {
            var answer = await rig.Page.LinkAsync(new LinkAsk(LinkVerb.OpenFolder, token, Folder: folder));

            await Assert.That(answer).IsTypeOf<LinkAnswer.Open>().Because(folder);
            await Assert.That(((LinkAnswer.Open)answer).Directory).IsEqualTo(expected);
            await Assert.That(Directory.Exists(expected)).IsTrue().Because($"the {folder} folder is made before it is opened, as the button's was");
        }

        var checkout = CensusPageSessions.IdOf(DashboardTests.CheckoutRounding);
        var session = await rig.Page.LinkAsync(new LinkAsk(LinkVerb.OpenSession, token, Session: checkout));

        await Assert.That(session).IsTypeOf<LinkAnswer.Open>();
        await Assert.That(((LinkAnswer.Open)session).Directory).IsEqualTo(DashboardTests.CheckoutRounding);

        // A wrong token of the right length, the token and more, a path or an unknown name in place
        // of a folder's, and a session nothing holds.
        LinkAsk[] refused =
        [
            new(LinkVerb.OpenFolder, new string('A', token.Length), Folder: "data"),
            new(LinkVerb.OpenFolder, token + "A", Folder: "data"),
            new(LinkVerb.OpenFolder, PageGate.NewToken(), Folder: "data"),
            new(LinkVerb.OpenFolder, token, Folder: @"C:\Windows"),
            new(LinkVerb.OpenFolder, token, Folder: "browsers"),
            new(LinkVerb.OpenSession, token, Session: "0000000000000000"),
            new(LinkVerb.OpenSession, token, Session: DashboardTests.CheckoutRounding),
        ];

        foreach (var ask in refused)
        {
            await Assert.That(await rig.Page.LinkAsync(ask)).IsTypeOf<LinkAnswer.Refused>().Because(PageLinks.Described(ask));
        }

        // The link's own start opens the folder, never the background.
        await Assert.That(rig.Host.Opened).IsEmpty();
    }

    /// <remarks>
    /// A folder link clicked while no background answers opens nothing and only writes a line in
    /// the log, so this sentence is all the person gets.
    /// </remarks>
    [Test]
    public async Task ThePageThatStopsAnsweringSaysToStartBrowserAiFromTheStartMenu()
    {
        await using var installed = await PageRig.CreateAsync(facts: facts => facts with { LinkScheme = Scheme });

        var page = await PageRig.GetAsync(await installed.HandOutAsync());

        await Assert.That(page.Body).Contains($"data-unanswered=\"{PageContent.Text(PageContent.Unanswered(installed: true))}\"");
        await Assert.That(PageContent.Unanswered(installed: true)).Contains("Start BrowserAI from the Start Menu");

        await using var bare = await PageRig.CreateAsync(installed: false);

        var plain = await PageRig.GetAsync(await bare.HandOutAsync());

        await Assert.That(plain.Body).Contains("data-unanswered=\"BrowserAI is not answering this page.\"");
    }

    /// <summary>Every link's address in a page, as it is written in the markup.</summary>
    [GeneratedRegex("<a [^>]*href=\"(?<href>[^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex Hrefs();
}
