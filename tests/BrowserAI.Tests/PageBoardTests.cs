// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using BrowserAI.Background;
using BrowserAI.Page;
using BrowserAI.Page.Start;
using BrowserAI.Proxy;
using BrowserAI.Registration;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// BrowserAI's page: the home with its cards and the page behind each, read over raw HTTP and raw event streams
/// from the product's <see cref="PageService"/>, with stand-ins for the background and the desktop and with a
/// clock moved by hand. What only a browser can show is in <see cref="PageBrowserTests"/>.
/// </summary>
internal sealed class PageBoardTests
{
    /// <summary>The instant every rig's clock starts at.</summary>
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    /// <summary>The actions a page may post. None of them removes a session or its folder.</summary>
    private static readonly HashSet<string> Actions =
    [
        with(StringComparer.Ordinal),
        "open-folder",
        "open-session",
        "measure-sessions",
        "install-now",
        "read-registration",
        "register",

        // Takes away the notice after an update, and no file.
        "dismiss-notice",

        // An app's switch, which removes BrowserAI's entry from that app when it is turned off, and the switch
        // for using its tools without asking.
        "set-up-in",
        "tools-without-asking",

        // The switch for code of an agent's own. It writes one word and deletes nothing.
        "own-code",

        // For settings that cannot be read: the old file is kept.
        "reset-settings",
    ];

    /// <summary>
    /// An address handed out by a start, a toast or <c>--sessions</c> can be opened much later, in a tab with
    /// another number.
    /// </summary>
    [Test]
    public async Task EveryAddressHandedOutBeforeLandsOnThePageThatNowHoldsWhatItHeld()
    {
        await using var rig = await PageRig.CreateAsync();

        var home = await rig.HandOutAsync(PageKind.Status);
        var sessions = await rig.HandOutAsync(PageKind.Sessions);
        var update = await rig.HandOutAsync(PageKind.Update);
        var changelog = await rig.HandOutAsync(PageKind.Changelog);

        await Assert.That(home).IsEqualTo(rig.Root + "?tab=1");
        await Assert.That(sessions).IsEqualTo(rig.Root + "sessions?tab=2");
        await Assert.That(update).IsEqualTo(rig.Root + "update?tab=3");
        await Assert.That(changelog).IsEqualTo(rig.Root + "changelog?tab=4");

        var overview = await PageRig.GetAsync(home);

        await Assert.That(overview.Status).IsEqualTo(200).Because(overview.Raw);
        await Assert.That(overview.Body).Contains("<h1>All quiet</h1>");
        await Assert.That(overview.Body).Contains("BrowserAI is running. No conversation is using it right now.");

        foreach (var card in new[] { "Right now", "Update", "Your AI apps", "Storage", "This install" })
        {
            await Assert.That(overview.Body).Contains("<h2>" + card + "</h2>").Because(card);
        }

        await Assert.That(overview.Body).Contains("<span class=\"version\">9.0.0</span>");

        var conversations = await PageRig.GetAsync(sessions);

        await Assert.That(conversations.Body).Contains("<h1 class=\"page-title\">Conversations and browsers</h1>");
        await Assert.That(conversations.Body).Contains(Crumbs(2));

        var updatePage = await PageRig.GetAsync(update);

        await Assert.That(updatePage.Body).Contains("<h1 class=\"page-title\">No update is waiting</h1>");
        await Assert.That(updatePage.Body).Contains(Crumbs(3));

        var whatIsNew = await PageRig.GetAsync(changelog);

        await Assert.That(whatIsNew.Body).Contains("<h1 class=\"page-title\">What is new</h1>");
        await Assert.That(whatIsNew.Body).Contains(Crumbs(4));

        // An address an older tab kept, with another number: the same home, and every link in it keeps that
        // number.
        var older = await PageRig.GetAsync(rig.Root + "?tab=7");

        await Assert.That(older.Body).Contains("data-tab=\"7\"");
        await Assert.That(older.Body).Contains("<h1>All quiet</h1>");
        await Assert.That(older.Body).Contains("href=\"sessions?tab=7\"");
        await Assert.That(older.Body).DoesNotContain("?tab=1\"");

        // Every page's name reads back as the page.
        foreach (var kind in Enum.GetValues<PageKind>())
        {
            await Assert.That(PageNames.Parse(PageNames.Of(kind))).IsEqualTo(kind);
        }
    }

    [Test]
    public async Task EachPageBehindACardIsServedAtItsRouteAndBeginsWithAWayBack()
    {
        await using var rig = await PageRig.CreateAsync();

        rig.Sessions.Snapshot = Busy();
        _ = await rig.HandOutAsync();

        (string Route, string Heading)[] pages =
        [
            ("setup?tab=1", "Your AI apps"),
            ("storage?tab=1", "Storage"),
            ("install?tab=1", "This install"),
        ];

        foreach (var (route, heading) in pages)
        {
            var page = await PageRig.GetAsync(rig.Root + route);

            await Assert.That(page.Status).IsEqualTo(200).Because(route);
            await Assert.That(page.Body).Contains($"<h1 class=\"page-title\">{heading}</h1>").Because(route);
            await Assert.That(page.Body).Contains(Crumbs(1)).Because(route);
        }

        var nothing = await PageRig.GetAsync(rig.Root + "nonsense?tab=1");

        await Assert.That(nothing.Status).IsEqualTo(404);
        await Assert.That(nothing.Body).IsEmpty();
    }

    [Test]
    public async Task TheStoragePageSaysHowOldItsMeasurementIsOnceItIsNotFresh()
    {
        await using var rig = await PageRig.CreateAsync();

        rig.Sessions.Snapshot = Busy();
        rig.Folders.Folders = [new SessionFolder(OpaqueId.Of(CheckoutRounding), CheckoutRounding, 1024 * 1024)];
        rig.Folders.At = rig.Clock.GetUtcNow() - (BrowserAI.Sessions.SessionTimes.FolderSizesFreshFor * 5);

        _ = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Storage));

        using var storage = await rig.StreamAsync(rig.Gate.Root, 1, "storage");

        var stale = await StateContainingAsync(storage, "min ago");

        await Assert.That(stale).IsNotNull();
        await Assert.That(stale!).Contains($"Measured at {PageWords.ClockToTheSecond(rig.Folders.At)}, 5 min ago.");

        // Measured again at the page's own now: the time, and no age.
        rig.Folders.At = rig.Clock.GetUtcNow();

        await Assert.That((await rig.ActAsync("""{"action":"measure-sessions"}""")).Status).IsEqualTo(204);

        var fresh = await StateContainingAsync(storage, $"Measured at {PageWords.ClockToTheSecond(rig.Folders.At)}.");

        await Assert.That(fresh).IsNotNull();
        await Assert.That(fresh!).DoesNotContain("min ago");
    }

    /// <summary>
    /// The age of the sizes is the time that passed since. A clock that is set back meanwhile does not hide it, neither in
    /// what the page is drawn with nor in the moment from which its script counts on.
    /// </summary>
    [Test]
    public async Task TheAgeOfAMeasurementStaysOnTheStoragePageWhenTheClockIsSetBack()
    {
        await using var rig = await PageRig.CreateAsync();

        rig.Folders.Folders = [new SessionFolder(OpaqueId.Of(CheckoutRounding), CheckoutRounding, 1024 * 1024)];

        var at = rig.Folders.At = rig.Clock.GetUtcNow();

        _ = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Storage));
        await Assert.That(await WaitForAsync(() => rig.Page.View(PageKind.Storage).Folders is not null)).IsTrue();

        rig.Clock.SetTheWallClock(TimeSpan.FromHours(-1));
        rig.Clock.Advance(TimeSpan.FromMinutes(10));

        await Assert.That(rig.Clock.GetUtcNow()).IsLessThan(at);

        var drawn = StorageContent.Render(rig.Page.View(PageKind.Storage));

        await Assert.That(drawn).Contains($"Measured at {PageWords.ClockToTheSecond(at)}, 10 min ago.");
        await Assert.That(drawn).Contains($"data-measured-at=\"{(rig.Clock.GetUtcNow() - TimeSpan.FromMinutes(10)).ToUnixTimeMilliseconds()}\"");
    }

    /// <summary>
    /// The page measures by itself when it is opened. A click during that is answered at once on every tab, with the
    /// words of a measurement the person asked for, which stay until the one after the click has ended.
    /// </summary>
    [Test]
    public async Task MeasureAgainSaysSoAlsoWhileThePageMeasuresByItself()
    {
        await using var rig = await PageRig.CreateAsync();

        rig.Sessions.Snapshot = Busy();
        rig.Folders.Folders = [new SessionFolder(OpaqueId.Of(CheckoutRounding), CheckoutRounding, 1024 * 1024)];

        _ = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Storage));
        await Assert.That(await WaitForAsync(() => rig.Page.View(PageKind.Storage).Folders is not null)).IsTrue();

        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var later = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        rig.Folders.Hold = hold;
        _ = await PageRig.GetAsync(rig.Root + "storage?tab=1");
        await Assert.That(await WaitForAsync(() => rig.Folders.Measured is 2)).IsTrue();

        using var storage = await rig.StreamAsync(rig.Gate.Root, 1, "storage");

        try
        {
            await Assert.That((await storage.NextNamedAsync(PageEvents.State))!.Member("html")).DoesNotContain("Measuring again.");
            await Assert.That((await rig.ActAsync("""{"action":"measure-sessions"}""")).Status).IsEqualTo(204);
            await Assert.That(await StateContainingAsync(storage, "Measuring again.")).IsNotNull();

            // The measurement of the page itself ends, and the one that was asked for runs.
            rig.Folders.Hold = later;
            hold.SetResult();
            await Assert.That(await WaitForAsync(() => rig.Folders.Measured is 3)).IsTrue();
            await Assert.That(rig.Page.View(PageKind.Storage).Measuring).IsTrue();
        }
        finally
        {
            _ = hold.TrySetResult();
            rig.Folders.At = DateTimeOffset.UnixEpoch.AddMinutes(9);
            later.SetResult();
        }

        await Assert.That(await StateContainingAsync(storage, $"Measured at {PageWords.ClockToTheSecond(rig.Folders.At)}")).IsNotNull();
    }

    /// <summary>
    /// A measurement that <c>browserai_list</c> asked for is on an open storage page a second later, and so is its
    /// time where the sizes are the same. The page measures nothing for it.
    /// </summary>
    [Test]
    public async Task AnOpenStoragePageShowsAMeasurementThatAnAgentAskedFor()
    {
        const long MiB = 1024 * 1024;

        await using var rig = await PageRig.CreateAsync();

        rig.Sessions.Snapshot = Busy();
        rig.Folders.Folders = [new SessionFolder(OpaqueId.Of(CheckoutRounding), CheckoutRounding, 96 * MiB)];

        _ = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Storage));

        using var storage = await rig.StreamAsync(rig.Gate.Root, 1, "storage");

        await Assert.That(await StateContainingAsync(storage, "96 MB")).IsNotNull();

        // The first look of the watch asks for one more, because it sees which sessions are held.
        var at = DateTimeOffset.UnixEpoch.AddMinutes(1);

        rig.Folders.At = at;
        rig.Clock.Advance(PageService.HoldsWatchPeriod);

        await Assert.That(await StateContainingAsync(storage, $"Measured at {PageWords.ClockToTheSecond(at)}")).IsNotNull();

        // The page can still be measuring once more, and what that finds would take the place of the agent's measurement.
        // The word for a measurement that a person asked for stays until none waits any more.
        await Assert.That((await rig.ActAsync("""{"action":"measure-sessions"}""")).Status).IsEqualTo(204);
        await WaitUntilAsync(() => !rig.Page.View(PageKind.Storage).Measuring, "the page's own measurements never ended");

        var measured = rig.Folders.Measured;

        at = at.AddMinutes(1);

        rig.Folders.Latest = new FolderMeasure(at, [new SessionFolder(OpaqueId.Of(CheckoutRounding), CheckoutRounding, 377 * MiB)]);
        rig.Clock.Advance(PageService.HoldsWatchPeriod);

        await Assert.That(rig.Page.View(PageKind.Storage).Folders).IsSameReferenceAs(rig.Folders.Latest);
        await Assert.That(await StateContainingAsync(storage, "377 MB")).Contains($"Measured at {PageWords.ClockToTheSecond(at)}");

        rig.Folders.Latest = rig.Folders.Latest with { MeasuredAt = at.AddMinutes(1) };
        rig.Clock.Advance(PageService.HoldsWatchPeriod);

        await Assert.That(rig.Page.View(PageKind.Storage).Folders).IsSameReferenceAs(rig.Folders.Latest);
        await Assert.That(await StateContainingAsync(storage, $"Measured at {PageWords.ClockToTheSecond(at.AddMinutes(1))}")).IsNotNull();
        await Assert.That(rig.Folders.Measured).IsEqualTo(measured);
    }

    /// <summary>
    /// A measurement that failed is said, with the button that measures again, also before the first one that
    /// worked. The next that works takes the sentence away.
    /// </summary>
    [Test]
    public async Task AMeasurementThatFailsIsSaidWithTheButtonThatMeasuresAgain()
    {
        const string Unmeasured = "BrowserAI could not measure the session folders.";
        const string Again = "data-action=\"measure-sessions\"";

        await using var rig = await PageRig.CreateAsync();

        rig.Sessions.Snapshot = Busy();
        rig.Folders.Folders = [new SessionFolder(OpaqueId.Of(CheckoutRounding), CheckoutRounding, 1024 * 1024)];
        rig.Folders.Failure = new IOException("The disk did not answer.");

        _ = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Storage));

        using (var storage = await rig.StreamAsync(rig.Gate.Root, 1, "storage"))
        {
            var failed = await StateContainingAsync(storage, Unmeasured);

            await Assert.That(failed).IsNotNull();
            await Assert.That(failed!).Contains(Again);
            await Assert.That(failed).Contains("The disk did not answer.");
            await Assert.That(failed).DoesNotContain("Measuring the session folders.");
        }

        await Assert.That((await PageRig.GetAsync(rig.Root + "?tab=1")).Body).Contains("The session folders could not be measured.");

        rig.Folders.Failure = null;

        using (var storage = await rig.StreamAsync(rig.Gate.Root, 1, "storage"))
        {
            await Assert.That((await rig.ActAsync("""{"action":"measure-sessions"}""")).Status).IsEqualTo(204);

            var measured = await StateContainingAsync(storage, "1 MB");

            await Assert.That(measured).IsNotNull();
            await Assert.That(measured!).DoesNotContain(Unmeasured);
        }
    }

    /// <summary>A folder that could not be measured is not counted as an empty one, on the home and on the storage page.</summary>
    [Test]
    public async Task AFolderThatCouldNotBeMeasuredMakesTheSumsLowerBounds()
    {
        const long MiB = 1024 * 1024;
        const string Unknown = "Could not be measured";
        const string Bar = "<svg class=\"bar\"";
        const string Invoice = @"C:\Code\billing\.work\invoice-export";

        var open = new SessionFolder(OpaqueId.Of(CheckoutRounding), CheckoutRounding, null);
        var closed = new SessionFolder(OpaqueId.Of(Invoice), Invoice, 96 * MiB);

        await using var rig = await PageRig.CreateAsync();

        rig.Sessions.Snapshot = Busy();

        static string big(string words) => $"<p class=\"big\">{words}</p>";

        PageView view(params SessionFolder[] folders) => rig.Page.View(PageKind.Storage) with { Sessions = rig.Sessions.Snapshot, Folders = new FolderMeasure(Now, folders) };

        string home(params SessionFolder[] folders) => PageContent.Fragment(view(folders), PageKind.Status, 1, Occasion.Ordinary, Now);

        var alone = StorageContent.Render(view(open));

        await Assert.That(alone).Contains(big(Unknown));
        await Assert.That(home(open)).Contains(big(Unknown));
        await Assert.That(home(open)).DoesNotContain(Bar);

        var both = StorageContent.Render(view(closed, open));

        await Assert.That(both).Contains(big("At least 96 MB"));
        await Assert.That(both).Contains(big("96 MB"));
        await Assert.That(both).Contains(big(Unknown));
        await Assert.That(home(closed, open)).Contains(big("At least 96 MB"));
        await Assert.That(home(closed, open)).DoesNotContain(Bar);
        await Assert.That(home(closed)).Contains(Bar);
        await Assert.That(home(closed)).Contains(big("96 MB"));
    }

    [Test]
    public async Task TheHomeAndTheStoragePageSayEachSessionFoldersSizeAndWhichAreNotOpen()
    {
        const long MiB = 1024 * 1024;

        await using var rig = await PageRig.CreateAsync();

        const string Invoice = @"C:\Code\billing\.work\invoice-export";
        const string Search = @"C:\Code\acme-shop\.work\search-slow-network";

        rig.Sessions.Snapshot = Busy();
        rig.Folders.Folders =
        [
            new SessionFolder(OpaqueId.Of(CheckoutRounding), CheckoutRounding, 96 * MiB),
            new SessionFolder(OpaqueId.Of(Invoice), Invoice, 214 * MiB),
            new SessionFolder(OpaqueId.Of(Search), Search, 377 * MiB),
        ];

        // The page, which asks for the measurement, and then its stream, as a browser opens them.
        _ = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Storage));

        using var storage = await rig.StreamAsync(rig.Gate.Root, 1, "storage");

        var html = await StateContainingAsync(storage, "377 MB");

        await Assert.That(html).IsNotNull();
        await Assert.That(html!).Contains("687 MB").Because("the three folders together");
        await Assert.That(html).Contains("Open now");
        await Assert.That(html).Contains("Not open now");

        // Largest first.
        var search = html.IndexOf("search-slow-network", StringComparison.Ordinal);
        var invoice = html.IndexOf("invoice-export", StringComparison.Ordinal);
        var checkout = html.IndexOf("checkout-rounding", StringComparison.Ordinal);

        await Assert.That(search).IsGreaterThan(-1);
        await Assert.That(search).IsLessThan(invoice);
        await Assert.That(invoice).IsLessThan(checkout);
        await Assert.That(html).Contains("data-action=\"open-session\" data-session=\"" + OpaqueId.Of(Invoice) + "\"");

        // A folder not open now opens by the name the page was given.
        var opened = await rig.ActAsync($$"""{"action":"open-session","session":"{{OpaqueId.Of(Invoice)}}"}""");

        await Assert.That(opened.Status).IsEqualTo(204);
        await Assert.That(rig.Host.Opened.ToArray()).Contains(Invoice);

        // The home's card says the whole and its two parts.
        _ = await rig.HandOutAsync();

        using var home = await rig.StreamAsync(rig.Gate.Root, 2);

        var card = await StateContainingAsync(home, "2 folders not open now");

        await Assert.That(card).IsNotNull();
        await Assert.That(card!).Contains("687 MB");
        await Assert.That(card).Contains("1 folder open now");
        await Assert.That(card).Contains("in 3 session folders on this PC");
    }

    /// <summary>
    /// The sentence that a newer version installs by itself is said only where BrowserAI checks for one, and not
    /// beside a refused source or a development build that checks nothing.
    /// </summary>
    [Test]
    public async Task WhereUpdatesComeFromAndTheLastCheckAreSaidWhereTheUpdateIs()
    {
        const string InstallsByItself = "When a newer version is out, BrowserAI downloads it and installs it once nothing uses BrowserAI.";
        var at = Now.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

        await using (var rig = await PageRig.CreateAsync())
        {
            var home = await PageRig.GetAsync(await rig.HandOutAsync());

            await Assert.That(home.Body).Contains("No update is waiting");
            await Assert.That(home.Body).Contains($"BrowserAI last checked GitHub releases at {at}.");
            await Assert.That(home.Body).Contains(InstallsByItself);

            var install = await PageRig.GetAsync(rig.Root + "install?tab=1");

            await Assert.That(install.Body).Contains("from GitHub releases");
            await Assert.That(install.Body).Contains($"<dt>Last check</dt><dd>{at}</dd>");
        }

        var folder = new NothingHolds { Watching = new UpdateWatch(UpdateChecks.Checking, UpdateSourceKind.Folder, @"C:\BrowserAI-feed", null, Now) };

        await using (var rig = await PageRig.CreateAsync(holds: folder))
        {
            var home = await PageRig.GetAsync(await rig.HandOutAsync());

            await Assert.That(home.Body).Contains($"BrowserAI last checked its update folder at {at}.");

            var install = await PageRig.GetAsync(rig.Root + "install?tab=1");

            await Assert.That(install.Body).Contains("from a folder on this PC");
            await Assert.That(install.Body).Contains(PageContent.Text(@"C:\BrowserAI-feed"));
        }

        var refused = new NothingHolds { Watching = new UpdateWatch(UpdateChecks.SourceRefused, UpdateSourceKind.None, null, "'feed' is neither an absolute http or https URL nor a fully qualified folder path.", null) };

        await using (var rig = await PageRig.CreateAsync(holds: refused))
        {
            var home = await PageRig.GetAsync(await rig.HandOutAsync());

            await Assert.That(home.Body).Contains("BrowserAI does not check for updates, because the update source its install named was refused.");
            await Assert.That(home.Body).DoesNotContain("last checked");
            await Assert.That(home.Body).DoesNotContain(InstallsByItself).Because("a home that says BrowserAI does not check said a newer version installs by itself");
        }

        var development = new NothingHolds { Watching = new UpdateWatch(UpdateChecks.PreReleaseUrl, UpdateSourceKind.Url, "https://example.invalid/feed", null, null) };

        await using (var rig = await PageRig.CreateAsync(holds: development))
        {
            var home = await PageRig.GetAsync(await rig.HandOutAsync());

            await Assert.That(home.Body).Contains("This development build does not check for updates, because its install named a web address and it checks only a folder.");
            await Assert.That(home.Body).DoesNotContain(InstallsByItself).Because("a development build that checks nothing said a newer version installs by itself");
        }

        await using (var rig = await PageRig.CreateAsync(installed: false))
        {
            var home = await PageRig.GetAsync(await rig.HandOutAsync());

            await Assert.That(home.Body).Contains(PageContent.Text(PageContent.NotInstalledSentence));
        }
    }

    /// <summary>
    /// The length comes from <see cref="PageFacts.RelayHold"/>, and a length the relay does not have shows that no
    /// page writes the number itself.
    /// </summary>
    [Test]
    public async Task TheUpdatePageSaysHowLongAConversationHoldsTheUpdateFromTheRelaysCountdownAndTheHomeCountsWhatHoldsIt()
    {
        await using var rig = await PageRig.CreateAsync(holds: new ScriptedHolds { Snapshot = Held() }, facts: facts => facts with { RelayHold = TimeSpan.FromMinutes(7) });

        var home = await PageRig.GetAsync(await rig.HandOutAsync());

        await Assert.That(home.Body).Contains("Held by 1 window, 1 hidden browser and 1 active conversation.");
        await Assert.That(home.Body).DoesNotContain("after each call");

        var update = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Update));

        await Assert.That(update.Body).Contains("Each holds the update for 7 min after its app last sent BrowserAI a message.");
        await Assert.That(update.Body).DoesNotContain("ten minutes");
    }

    [Test]
    public async Task AWatchThatCannotBeReadIsLoggedAsItselfAndNotAsWhatHoldsTheUpdate()
    {
        using var logs = new CapturingLoggerProvider();
        await using var rig = await PageRig.CreateAsync(logs: logs, holds: new NothingHolds { WatchFailure = new InvalidOperationException("the update core is gone") });

        var home = await PageRig.GetAsync(await rig.HandOutAsync());

        await Assert.That(home.Status).IsEqualTo(200).Because(home.Raw);
        await Assert.That(home.Body).DoesNotContain("last checked");
        await Assert.That(logs.Records.Any(record => record.EventId.Id == 7017)).IsTrue().Because("the failed read of where updates come from was not logged under its own event");
        await Assert.That(logs.Logged("Where the updates come from could not be read for the page")).IsTrue();
        await Assert.That(logs.Logged("What holds the update could not be read for the page.")).IsFalse().Because("the failed read of where updates come from was logged as a read of what holds the update");
    }

    [Test]
    public async Task TheBackgroundsStartIsSaidAndHowItStarted()
    {
        var at = Now.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

        await using (var rig = await PageRig.CreateAsync())
        {
            var home = await PageRig.GetAsync(await rig.HandOutAsync());

            await Assert.That(home.Body).Contains($"Running since {at}");

            var install = await PageRig.GetAsync(rig.Root + "install?tab=1");

            await Assert.That(install.Body).Contains($"since {at}, started at sign-in");
        }

        await using (var rig = await PageRig.CreateAsync(facts: facts => facts with { StartedHow = BackgroundStart.Person }))
        {
            var install = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Install));

            await Assert.That(install.Body).Contains($"since {at}, started when you opened BrowserAI");
        }
    }

    /// <summary>How the background was started is read from what its task handed it.</summary>
    /// <param name="startedBy">What <c>--started-by</c> carried.</param>
    /// <param name="expected">How the page says it started.</param>
    [Test]
    [Arguments("$(Arg0)", BackgroundStart.SignIn)]
    [Arguments(PersonStart.StartedByPerson, BackgroundStart.Person)]
    [Arguments(PersonStart.StartedByTheInstaller, BackgroundStart.Installer)]
    [Arguments(PersonStart.StartedAfterAnUpdate, BackgroundStart.AfterUpdate)]
    [Arguments(PersonStart.StartedAfterAFailedUpdate, BackgroundStart.AfterFailedUpdate)]
    [Arguments(null, BackgroundStart.Unknown)]
    [Arguments("something-else", BackgroundStart.Unknown)]
    public async Task HowTheBackgroundStartedIsReadFromWhatItsTaskHandedIt(string? startedBy, BackgroundStart expected) =>
        await Assert.That(Program.BackgroundStartOf(startedBy)).IsEqualTo(expected);

    /// <summary>
    /// The watch reads once a second. The newest tab replaces every older one, so the home is opened after the
    /// conversations page and gets a change of its own.
    /// </summary>
    [Test]
    public async Task TheConversationsAndSessionsViewsArePushedOnEveryChange()
    {
        var holds = new ScriptedHolds();

        await using var rig = await PageRig.CreateAsync(holds: holds);

        // The session's folder weighs a mebibyte, so the state its measurement sends can be told from the one
        // before it.
        rig.Folders.Folders = [new SessionFolder(OpaqueId.Of(CheckoutRounding), CheckoutRounding, 1024 * 1024)];

        _ = await rig.HandOutAsync(PageKind.Sessions);

        using (var conversations = await rig.StreamAsync(rig.Gate.Root, 1, "sessions"))
        {
            await Assert.That(await StateContainingAsync(conversations, "No conversation is using BrowserAI")).IsNotNull();

            // A conversation connects with its sessions. A session opened, so its folder is measured, and the state
            // with its weight is the last one this change sends.
            rig.Sessions.Snapshot = Busy();
            rig.Clock.Advance(PageService.HoldsWatchPeriod);

            var connected = await StateContainingAsync(conversations, "1 MB");

            await Assert.That(connected).IsNotNull();
            await Assert.That(connected!).Contains(PageContent.Text("\"Fix the <checkout> total\""));
            await Assert.That(connected).Contains("checkout-rounding");

            // A session's browser closes.
            rig.Sessions.Snapshot = Busy(checkoutOpen: false);
            rig.Clock.Advance(PageService.HoldsWatchPeriod);

            var closed = await StateContainingAsync(conversations, "No browser open. An agent can open it again.");

            await Assert.That(closed).IsNotNull();

            // A second that changes nothing sends no changed view. The barrier is a change of another kind, a
            // downloaded version. Before it the closed view can come once more: the folder measurement which the
            // change started can land after the state of the close.
            rig.Clock.Advance(PageService.HoldsWatchPeriod);

            holds.Snapshot = new UpdateHoldSnapshot(Now, UpdateHoldState.Held, "9.9.9", [], [], []);
            rig.Clock.Advance(PageService.HoldsWatchPeriod);

            await Assert.That(await BarrierAfterTheSameViewAsync(conversations, closed!)).Contains("9.9.9");
        }

        // The home, in a tab of its own: every conversation ends, and the home says so.
        _ = await rig.HandOutAsync(PageKind.Status);

        using var home = await rig.StreamAsync(rig.Gate.Root, 2);

        await Assert.That(await StateContainingAsync(home, "3 conversations are using BrowserAI")).IsNotNull();

        rig.Sessions.Snapshot = SessionsSnapshot.Empty;
        rig.Clock.Advance(PageService.HoldsWatchPeriod);

        await Assert.That(await StateContainingAsync(home, "All quiet")).IsNotNull();
    }

    /// <summary>
    /// A conversation that gets another name in its app has it on an open page within the minute, also when it does
    /// nothing. The watch's second does not read the names, and nothing else tells BrowserAI of a new one.
    /// </summary>
    [Test]
    public async Task ANewNameOfAnIdleConversationReachesAnOpenPage()
    {
        const string Name = "Round the total once";

        await using var rig = await PageRig.CreateAsync();

        rig.Sessions.Snapshot = Busy();

        _ = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Sessions));

        using var conversations = await rig.StreamAsync(rig.Gate.Root, 1, "sessions");

        rig.Clock.Advance(PageService.HoldsWatchPeriod);

        var reads = rig.Sessions.Reads;

        rig.Sessions.Snapshot = rig.Sessions.Snapshot with
        {
            Connections = [.. rig.Sessions.Snapshot.Connections.Select(connection => connection.ProcessId is 301 ? connection with { Conversation = new ConversationName(Name, IsTitle: true) } : connection)],
        };

        rig.Clock.Advance(PageService.HoldsWatchPeriod);

        await Assert.That(rig.Sessions.Reads).IsEqualTo(reads).Because("the names are read from the apps' own records, which is too much for every second");

        var states = new List<string>();

        // Each step sends new figures, and the tab reads them before the next one. A minute in one step sends about as
        // many as may wait for a tab, and the tab would be let go when the page's sender gets no turn meanwhile.
        for (var passed = TimeSpan.Zero; passed < ProcessBounds.PageNamesInterval; passed += PageService.UsageInterval)
        {
            rig.Clock.Advance(PageService.UsageInterval);

            RawEvent? sent;

            while ((sent = await conversations.NextAsync()) is { Name: not PageEvents.Usage })
            {
                if (sent.Name is PageEvents.State)
                {
                    states.Add(sent.Member("html"));
                }
            }

            await Assert.That(sent).IsNotNull().Because($"no figures came {(passed + PageService.UsageInterval).TotalSeconds} s after the new name");
        }

        await Assert.That(rig.Sessions.Reads).IsEqualTo(reads + 1);
        await Assert.That(states.Find(static html => html.Contains(Name, StringComparison.Ordinal)) ?? await StateContainingAsync(conversations, Name)).IsNotNull();
    }

    /// <summary>
    /// A call that runs only while a page is loaded, between two looks of the watch, does not stay on the page
    /// as one that runs.
    /// </summary>
    [Test]
    public async Task ACallThatEndsBeforeTheNextLookOfTheWatchDoesNotStayOnThePage()
    {
        const string Running = "<span class=\"tag live\">Working</span>";

        static SessionsSnapshot calling(bool running)
        {
            var busy = Busy();

            return busy with
            {
                Connections = [.. busy.Connections.Select(connection => connection with { CallRuns = running && connection.ProcessId is 301 })],
            };
        }

        var holds = new ScriptedHolds();

        await using var rig = await PageRig.CreateAsync(holds: holds);

        rig.Sessions.Snapshot = calling(running: false);

        _ = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Sessions));

        using var conversations = await rig.StreamAsync(rig.Gate.Root, 1, "sessions");

        await Assert.That(await StateContainingAsync(conversations, "checkout-rounding")).DoesNotContain(Running);

        rig.Clock.Advance(PageService.HoldsWatchPeriod);

        rig.Sessions.Snapshot = calling(running: true);

        await Assert.That((await PageRig.GetAsync(rig.Root + "sessions?tab=1")).Body).Contains(Running);

        rig.Sessions.Snapshot = calling(running: false);
        rig.Clock.Advance(PageService.HoldsWatchPeriod);

        // The barrier is a change of another kind, a downloaded version.
        holds.Snapshot = new UpdateHoldSnapshot(Now, UpdateHoldState.Held, "9.9.9", [], [], []);
        rig.Clock.Advance(PageService.HoldsWatchPeriod);

        await Assert.That(await StateContainingAsync(conversations, "9.9.9")).DoesNotContain(Running);
    }

    /// <summary>The page deletes nothing. Only the agent that made a session, or the person, deletes its folder.</summary>
    [Test]
    public async Task ThePageOffersNoDeleteAndADeleteSentIsRefused()
    {
        using var scratch = await ScratchDirectory.CreateAsync("dashboard-no-delete");

        var folders = new List<SessionFolder>();

        foreach (var name in new[] { "one", "two", "three" })
        {
            var directory = Directory.CreateDirectory(Path.Combine(scratch.Path, name)).FullName;

            await File.WriteAllTextAsync(Path.Combine(directory, "browserai.data"), name);
            folders.Add(new SessionFolder(OpaqueId.Of(directory), directory, name.Length));
        }

        // After an update, so that the home also carries the notice's dismiss.
        await using var rig = await PageRig.CreateAsync(registration: new FakeRegistration { State = Apps() }, occasion: Occasion.AfterUpdate);

        rig.Sessions.Snapshot = Busy();
        rig.Folders.Folders = folders;
        _ = await rig.HandOutAsync();

        foreach (var kind in Enum.GetValues<PageKind>())
        {
            var route = PageNames.RouteOf(kind) + "?tab=1";
            var page = await PageRig.GetAsync(rig.Root + route);

            foreach (Match action in Regex.Matches(page.Body, "data-action=\"(?<action>[^\"]*)\""))
            {
                await Assert.That(Actions).Contains(action.Groups["action"].Value).Because(route);
            }

            await Assert.That(Regex.IsMatch(page.Body, ">\\s*(Delete|Remove the folder|Clean up)", RegexOptions.IgnoreCase)).IsFalse().Because(route);
        }

        foreach (var body in new[]
        {
            $$"""{"action":"delete-session","session":"{{folders[0].Id}}"}""",
            $$"""{"action":"destroy-session","session":"{{folders[1].Id}}"}""",
            $$"""{"action":"delete-folder","folder":"{{folders[2].Id}}"}""",
            """{"action":"clean-up"}""",
        })
        {
            var answer = await rig.ActAsync(body);

            await Assert.That(answer.Status).IsEqualTo(404).Because(body);
        }

        await Assert.That((await rig.ActAsync("""{"action":"measure-sessions"}""")).Status).IsEqualTo(204);

        foreach (var folder in folders)
        {
            await Assert.That(File.Exists(Path.Combine(folder.Directory, "browserai.data"))).IsTrue().Because(folder.Directory);
        }
    }

    /// <summary>
    /// The page grows in height with the number of rows. The list for a narrow window is on it at any size, and the
    /// stylesheet decides which of the two is seen, at <see cref="PageAssets.MapMinimumWidth"/>.
    /// </summary>
    [Test]
    public async Task TheMapIsDrawnWhateverTheNumberOfConversationsAndSessions()
    {
        await using var rig = await PageRig.CreateAsync();

        foreach (var rows in new[] { 3, 8, 9, 16, 40 })
        {
            var snapshot = ConversationsMapTests.Rows(rows);
            var board = PageBoard.Of(snapshot);

            rig.Sessions.Snapshot = snapshot;

            var page = (await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Sessions))).Body;
            var map = ConversationsMapTests.MapOf(page);
            var drawn = $"{rows} rows, {board.All.Count} sessions";

            await Assert.That(page).Contains("<div class=\"map\" id=\"map\">").Because(drawn);
            await Assert.That(Regex.Count(map, "<div class=\"left\" data-row=\"")).IsEqualTo(rows).Because(drawn);
            await Assert.That(Regex.Count(map, "<div class=\"right\" data-row=\"")).IsEqualTo(rows).Because(drawn);
            await Assert.That(Regex.Count(map, "id=\"n-s-")).IsEqualTo(board.All.Count).Because(drawn);
            await Assert.That(map).Contains("<div class=\"hub-cell\" data-inspect=\"hub\">").Because(drawn);
            await Assert.That(page).Contains("<div class=\"list-view\">").Because(drawn);
            await Assert.That(page).DoesNotContain("too many").Because(drawn);
            await Assert.That(page).DoesNotContain("crowded").Because(drawn);
        }

        await Assert.That(PageBoard.Of(ConversationsMapTests.Rows(16)).All.Count).IsGreaterThan(12);
    }

    /// <summary>
    /// The page speaks a person's words. Pids and command lines are folded under the details for troubleshooting,
    /// which the scan leaves out.
    /// </summary>
    [Test]
    public async Task NoPageCallsAnAppAClientOrShowsAPidOutsideItsDetailsForTroubleshooting()
    {
        string[] forbidden = ["client", "pid", "driven by", "driven through", "registered", "register", "relay", "connection, pid"];

        await using var rig = await PageRig.CreateAsync(registration: new FakeRegistration { State = Apps() }, holds: new ScriptedHolds { Snapshot = Held() });

        rig.Sessions.Snapshot = Busy();
        rig.Folders.Folders = [new SessionFolder(OpaqueId.Of(CheckoutRounding), CheckoutRounding, 1024)];
        _ = await rig.HandOutAsync();

        foreach (var kind in Enum.GetValues<PageKind>())
        {
            var route = PageNames.RouteOf(kind) + "?tab=1";

            // As a browser does: the page first, which starts what it is drawn from, then its stream.
            _ = await PageRig.GetAsync(rig.Root + route);

            using var stream = await rig.StreamAsync(rig.Gate.Root, 1, PageNames.Of(kind));

            // The state after the registration and the measurement are in.
            var html = await StateContainingAsync(stream, kind is PageKind.Setup ? "Read at" : string.Empty);

            await Assert.That(html).IsNotNull().Because(route);

            // The rig's own folder is taken out before the scan: the page names folders inside this checkout, and
            // the path of a checkout can hold any of these words.
            var shown = WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(html!, "<details.*?</details>", " ", RegexOptions.Singleline), "<[^>]+>", " "))
                .Replace(rig.Folder, " ", StringComparison.OrdinalIgnoreCase);

            foreach (var word in forbidden)
            {
                await Assert.That(Regex.IsMatch(shown, "\\b" + Regex.Escape(word) + "\\b", RegexOptions.IgnoreCase)).IsFalse().Because($"{route} says '{word}' outside its details: {shown}");
            }
        }
    }

    [Test]
    public async Task EveryPageCarriesOneScriptFromItsOwnOriginAndNothingInline()
    {
        await using var rig = await PageRig.CreateAsync(registration: new FakeRegistration { State = Apps() });

        rig.Sessions.Snapshot = Busy();
        _ = await rig.HandOutAsync();

        foreach (var kind in Enum.GetValues<PageKind>())
        {
            var route = PageNames.RouteOf(kind) + "?tab=1";
            var page = await PageRig.GetAsync(rig.Root + route);

            await Assert.That(page.Status).IsEqualTo(200).Because(route);
            await Assert.That(page.Body.Split("<script").Length).IsEqualTo(2).Because(route);
            await Assert.That(page.Body).Contains("<script src=\"page.js\" defer></script>").Because(route);
            await Assert.That(Regex.IsMatch(page.Body, "\\sstyle\\s*=", RegexOptions.IgnoreCase)).IsFalse().Because(route);
            await Assert.That(Regex.IsMatch(page.Body, "\\son[a-z]+\\s*=", RegexOptions.IgnoreCase)).IsFalse().Because(route);
            await Assert.That(page.Body).DoesNotContain("<style").Because(route);
        }
    }

    /// <summary>The folder of the session the first conversation of <see cref="Busy"/> uses.</summary>
    internal const string CheckoutRounding = @"C:\Code\acme-shop\.work\checkout-rounding";

    /// <summary>The way back every page but the home begins with, for one tab.</summary>
    internal static string Crumbs(int tab) =>
        "<nav class=\"crumbs\" aria-label=\"Where you are\"><a id=\"l-crumb-home\" href=\"./?tab=" + tab.ToString(CultureInfo.InvariantCulture) + "\">Overview</a>";

    /// <summary>
    /// A busy afternoon: three conversations, one in a VS Code window working now, one in a terminal with a window
    /// on the screen, and a Codex one with no browser yet; and one session kept after its conversation ended.
    /// </summary>
    internal static SessionsSnapshot Busy(bool checkoutOpen = true) =>
        Snapshot(
            [
                new HeldSession(CheckoutRounding, "reproducing the rounding error in the checkout total", BrowserOpen: checkoutOpen, DrivenBy: "claude-code", DrivenThrough: 301, IdleCloseAt: checkoutOpen ? Now.AddMinutes(7) : null),
                new HeldSession(@"C:\Code\market-notes\.work\pricing-compare", "comparing the three pricing pages side by side", BrowserOpen: true, Headed: true, DrivenBy: "claude-code", DrivenThrough: 302, IdleCloseAt: Now.AddMinutes(48)),
                new HeldSession(@"C:\Code\acme-shop\.work\login-flow-check", "checking that the sign-in survives a reload", BrowserOpen: true, Kept: true, IdleCloseAt: Now.AddMinutes(17)),
            ],
            [
                Connection(301, "claude-code", @"C:\Code\acme-shop", callRuns: true) with
                {
                    Conversation = new ConversationName("Fix the <checkout> total", IsTitle: true),
                    Window = new ClientWindow("1200-134360600000000000", @"C:\Code\acme-shop"),
                    Reconnect = RelayReconnect.None,
                },
                Connection(302, "claude-code", @"C:\Code\market-notes") with
                {
                    Conversation = ClientFolder.Unnamed("Claude Code", @"C:\Code\market-notes"),
                    Reconnect = RelayReconnect.McpReconnect,
                },
                Connection(303, "codex-mcp-client", @"C:\Code\docs-site") with
                {
                    Conversation = new ConversationName("Update the install guide screenshots", IsTitle: true),
                    Reconnect = RelayReconnect.NewConversation,
                },
            ]);

    /// <summary>A snapshot as the background gives the page one: the sessions it holds, and the apps connected to it.</summary>
    internal static SessionsSnapshot Snapshot(
        IReadOnlyList<HeldSession> held,
        IReadOnlyList<ConnectionEntry> connections,
        DateTimeOffset? at = null,
        IReadOnlyDictionary<string, IReadOnlyList<TraceEntry>>? traces = null) =>
        new(at ?? Now, 900, [.. held.Select(session => SessionEntry.Of(session, traces ?? new Dictionary<string, IReadOnlyList<TraceEntry>>()))], connections);

    /// <summary>An app's connection, through a relay with the pid given.</summary>
    internal static ConnectionEntry Connection(int pid, string? client = null, string folder = @"C:\work", bool callRuns = false) =>
        new($"{pid}-0", pid, client, client is null ? null : client is "claude-code" ? "2.1.300" : "0.165.0", folder, callRuns);

    /// <summary>Claude Code set up for all projects and Codex not set up, read as RegisterAI would answer.</summary>
    internal static AppState Apps() =>
        new()
        {
            Version = "9.0.0",
            InstallRoot = @"C:\install",
            DataRoot = @"C:\data",
            ServerCommand = @"C:\install\current\BrowserAI.exe",
            ServerRefusal = null,
            Clients =
            [
                new ClientState
                {
                    Client = TestApps.ClaudeCode,
                    ClientPath = @"C:\Users\sam\.local\bin\claude.exe",
                    ServerComposed = true,
                    UserScope = new RegistrationView(@"C:\Users\sam\.claude.json", @"C:\install\current\BrowserAI.exe", RegistrationOwnership.OursAndPresent, null),
                },
                new ClientState
                {
                    Client = TestApps.Codex,
                    ClientPath = @"C:\Users\sam\.codex\codex.exe",
                    ServerComposed = true,
                    UserScope = new RegistrationView(@"C:\Users\sam\.codex\config.toml", null, RegistrationOwnership.Absent, null),
                },
            ],
        };

    /// <summary>An update held by a hidden browser, a window and a conversation in a terminal.</summary>
    internal static UpdateHoldSnapshot Held() => new(
        Now,
        UpdateHoldState.Held,
        "9.1.0",
        [new HoldingSession(CheckoutRounding, "reproducing the rounding error in the checkout total", Now.AddMinutes(7))],
        [new HoldingSession(@"C:\Code\market-notes\.work\pricing-compare", "comparing the three pricing pages side by side", Now.AddMinutes(48))],
        [
            new HoldingRelay("claude-code 2.1.300", @"C:\Code\market-notes", Now.AddMinutes(8), CallInFlight: false, RelayReconnect.McpReconnect, "s2", ClientFolder.Unnamed("Claude Code", @"C:\Code\market-notes"))
            {
                ClientName = KnownClients.ClaudeCode,
                ClientVersion = "2.1.300",
            },
        ]);

    /// <summary>
    /// Reads states until the one with the barrier's version and returns it, or an empty string when the stream
    /// ended first. Every state before it has to be <paramref name="view"/> again, except for its live figures.
    /// </summary>
    private static async Task<string> BarrierAfterTheSameViewAsync(RawEventStream stream, string view)
    {
        var expected = WithoutLiveFigures(view);

        while (await stream.NextNamedAsync(PageEvents.State) is { } state)
        {
            var html = state.Member("html");

            if (html.Contains("9.9.9", StringComparison.Ordinal))
            {
                return html;
            }

            await Assert.That(WithoutLiveFigures(html)).IsEqualTo(expected).Because("a second that changed nothing sent a changed view of its own");
        }

        return string.Empty;
    }

    /// <summary>
    /// A state's html without the text of the elements that carry <c>data-usage</c> or <c>data-usage-chart</c>. The
    /// page's script writes each new reading into them, so they differ between two states with nothing else changed.
    /// </summary>
    private static string WithoutLiveFigures(string html) =>
        Regex.Replace(html, @"(?<open><(?<tag>[a-z]+)\b[^>]*\bdata-usage(?:-chart)?=""[^""]*""[^>]*>)(?s:.*?)(?<close></\k<tag>>)", "${open}${close}");

    /// <summary>
    /// Reads states off a stream until one carries the text. When none does, it throws with the last one, so that a
    /// failure says what the page showed in its place.
    /// </summary>
    /// <param name="stream">The tab's stream.</param>
    /// <param name="text">The text, as a person reads it or as the markup has it.</param>
    /// <param name="file">The file that waits.</param>
    /// <param name="line">Its line.</param>
    internal static async Task<string> StateContainingAsync(RawEventStream stream, string text, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        var what = $"a state of the page with '{text}'";
        var began = Stopwatch.GetTimestamp();
        var states = 0;
        string? last = null;

        while (await stream.NextNamedAsync(PageEvents.State) is { } state)
        {
            last = state.Member("html");
            states++;

            if (last.Contains(text, StringComparison.Ordinal) || last.Contains(PageContent.Text(text), StringComparison.Ordinal))
            {
                Patience.WaitedFor(what, Stopwatch.GetElapsedTime(began), file, line);
                return last;
            }
        }

        var waited = Stopwatch.GetElapsedTime(began);
        var why = stream.HasEnded
            ? $"the tab's stream ended after {Patience.Seconds(waited)}, with {stream.Farewell?.ToString() ?? "no goodbye"}"
            : $"{Patience.RanOut(what, waited, TestDefaults.InProcessHang, file, line)} for each event";

        throw new TimeoutException($"{what} never came: {why}. {states} states came before that, and the last was: {last ?? "none"}");
    }

    /// <summary>What holds the update, as the test sets it.</summary>
    internal sealed class ScriptedHolds : IUpdateHolds
    {
        public UpdateHoldSnapshot Snapshot { get; set; } = UpdateHoldSnapshot.Nothing(DateTimeOffset.UnixEpoch);

        public Task<UpdateHoldSnapshot> ReadAsync() => Task.FromResult(Snapshot);

        public UpdateHoldSnapshot ReadCountdown() => Snapshot;

        public Task<string?> InstallNowAsync(string version, CancellationToken cancellationToken) =>
            Task.FromResult<string?>("No update is downloaded and waiting, so there is nothing to install.");

        public UpdateWatch Watch() => new(UpdateChecks.Checking, UpdateSourceKind.GitHubReleases, null, null, DateTimeOffset.UnixEpoch);
    }
}
