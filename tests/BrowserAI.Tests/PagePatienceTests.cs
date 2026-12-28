// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Globalization;
using BrowserAI.App.Page;
using BrowserAI.Proxy;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// What the page does while something it reads or writes takes long, and what it reads while
/// nobody looks: a start is handed its address, a page is drawn from memory, and an open tab is
/// told the newest state last.
/// </summary>
/// <remarks>
/// <para>
/// <b>Added 2026-12-28.</b> Every creation, move, deletion and listing of the process runs on one
/// thread, in order (the maintainer's 80 b), so a walk over every session folder or the deletion
/// of a large one stands before whatever comes after it. A click on BrowserAI in the Start Menu
/// and every load of the page waited there, and a start left unanswered for
/// <see cref="ProcessBounds.PersonStartHungBound"/> ends the background with every browser.
/// </para>
/// <para>
/// <b>What is slow here is a stand-in the arm holds</b>, so no arm keeps that thread busy, and the
/// page's patience runs on the rig's own clock, which the arm moves.
/// </para>
/// </remarks>
internal sealed class PagePatienceTests
{
    /// <summary>What a session's page says of the first conversation of <see cref="DashboardTests.Busy"/> once it is named.</summary>
    private static readonly string Named = PageContent.Text("Fix the <checkout> total");

    /// <summary>
    /// A start is handed its address while the record of that address is still being written, and
    /// the records are written one after the other, the newest last, before the page has ended.
    /// </summary>
    /// <remarks>
    /// <b>Red with the hand-out awaiting its write</b>, <c>await WriteBehind(...)</c> without
    /// <c>InPatienceAsync</c> around it in <c>PageService.HandOutAsync</c>: no address is handed
    /// out while the write is held, and the first assertion fails once its hang detector is out.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AStartIsHandedItsAddressWhileTheRecordOfItIsStillBeingWritten()
    {
        var memory = new HeldMemory();

        await using var rig = await PageRig.CreateAsync(memory: memory);

        try
        {
            var first = rig.HandOutAsync();

            await Assert.That(await PastThePatienceAsync(rig.Clock, first)).IsTrue().Because("a start waits for its address, and the page's own record of it is no reason to keep it waiting");
            await Assert.That(await first).IsEqualTo(rig.Root + "?tab=1");

            var second = rig.HandOutAsync();

            await Assert.That(await PastThePatienceAsync(rig.Clock, second)).IsTrue();
            await Assert.That(await second).IsEqualTo(rig.Root + "?tab=2");
            await Assert.That(memory.Written.IsEmpty).IsTrue();
        }
        finally
        {
            memory.Hold.SetResult();
        }

        // The page's end waits for what is still being written: the next background reads it.
        await rig.Page.DisposeAsync();

        await Assert.That(string.Join(",", memory.Written)).IsEqualTo("1,2").Because("two writes at once would share one temporary file, and the older could end last");
    }

    /// <summary>
    /// A page is drawn from the background's memory while the read of the sessions takes long, the
    /// read's own state follows once it is in, and until then no second read is started.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Red with <c>RefreshSessionsAsync</c> awaiting its read</b>, <c>await
    /// ReadSessionsInTurnAsync()</c> without <c>InPatienceAsync</c> around it: the page is not
    /// answered while the read is held, and the first assertion fails once its hang detector is
    /// out.
    /// </para>
    /// <para>
    /// <b>Red as well with each caller reading for itself</b>, the <c>if</c> of
    /// <c>ReadSessionsInTurnAsync</c> taken out: the two refreshes add two reads to the one that
    /// is held, and nothing says which of the three ends last.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task APageIsDrawnFromMemoryWhileTheReadOfTheSessionsTakesLong()
    {
        await using var rig = await PageRig.CreateAsync();

        rig.Sessions.Snapshot = DashboardTests.Busy();

        var address = await rig.HandOutAsync(PageKind.Sessions);
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        rig.Sessions.Hold = hold;

        var asked = PageRig.GetAsync(address);

        await Assert.That(await PastThePatienceAsync(rig.Clock, asked)).IsTrue().Because("the browser's tab stays blank until the page is answered");

        var drawn = await asked;

        await Assert.That(drawn.Status).IsEqualTo(200).Because(drawn.Raw);
        await Assert.That(drawn.Body).Contains("checkout-rounding").Because("the background knows its sessions without reading anything");
        await Assert.That(drawn.Body).DoesNotContain(Named).Because("this conversation has never been named, so the arm would hold nothing if it were");

        // Asked again twice while the read runs: it makes one more after this one, and not two at once.
        var reads = rig.Sessions.Reads;

        await Assert.That((await rig.ActAsync("""{"action":"refresh-sessions"}""")).Status).IsEqualTo(204);
        await Assert.That((await rig.ActAsync("""{"action":"refresh-sessions"}""")).Status).IsEqualTo(204);
        await Assert.That(rig.Sessions.Reads).IsEqualTo(reads);

        // Once it is in, the open tab is sent the conversation's name.
        using var stream = await rig.StreamAsync(rig.Gate.Root, 1, "sessions");

        rig.Sessions.Hold = null;
        hold.SetResult();

        await Assert.That(await DashboardTests.StateContainingAsync(stream, "Fix the <checkout> total")).IsNotNull();
        await Assert.That(await WaitForAsync(() => rig.Sessions.Reads == reads + 1)).IsTrue();

        // And a late read after that keeps the name the last one found.
        var late = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        rig.Sessions.Hold = late;

        var again = PageRig.GetAsync(rig.Root + "sessions?tab=1");

        await Assert.That(await PastThePatienceAsync(rig.Clock, again)).IsTrue();
        await Assert.That((await again).Body).Contains(Named);

        late.SetResult();
    }

    /// <summary>
    /// The update page is drawn while the names of what holds the update take long, with
    /// BrowserAI's own words for each conversation; no second read of the names is started while
    /// the first runs, and the names are there once it is in.
    /// </summary>
    /// <remarks>
    /// <b>Red with <c>ReadHoldsAsync</c> awaiting <c>Holds.ReadAsync()</c></b> in place of
    /// <c>InPatienceAsync(named)</c>: the page is not answered while the names are held, and the
    /// first assertion fails once its hang detector is out.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheUpdatePageIsDrawnWhileTheNamesOfWhatHoldsItTakeLong()
    {
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holds = new CountedHolds { Snapshot = Held(), Hold = hold };

        await using var rig = await PageRig.CreateAsync(holds: holds);

        var asked = PageRig.GetAsync(await rig.HandOutAsync(PageKind.Update));

        await Assert.That(await PastThePatienceAsync(rig.Clock, asked)).IsTrue();

        var drawn = (await asked).Body;

        await Assert.That(drawn).Contains("Update 9.9.9 is ready to install");
        await Assert.That(drawn).Contains("<b>Claude Code in acme-shop</b>");
        await Assert.That(drawn).DoesNotContain(Named);
        await Assert.That(holds.Named).IsEqualTo(1);

        _ = await PageRig.GetAsync(rig.Root + "update?tab=1");

        await Assert.That(holds.Named).IsEqualTo(1).Because("the first read of the names has not ended");

        holds.Hold = null;
        hold.SetResult();

        // The late read ends on the pool, a moment after it is let go.
        await Assert.That(await WaitForAsync(async () => (await PageRig.GetAsync(rig.Root + "update?tab=1")).Body.Contains(Named, StringComparison.Ordinal))).IsTrue();
    }

    /// <summary>A folder of BrowserAI's that is there is opened without a wait for the file-system thread.</summary>
    /// <remarks>
    /// <b>Red with <c>MakeSureOfAsync</c> making the folder every time</b>, its <c>if</c> taken
    /// out: the answer is that thread's to give, so it is not there as the call returns. A link's
    /// start gives up after ten seconds, and the thread can be busy for longer.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AFolderThatIsThereIsOpenedWithoutTheFileSystemThread()
    {
        await using var rig = await PageRig.CreateAsync();

        _ = await rig.HandOutAsync();

        var token = rig.Gate.Token;

        // Twenty times, because the thread, idle here, could answer one of them in time.
        for (var time = 0; time < 20; time++)
        {
            var asked = rig.Page.LinkAsync(new LinkAsk(LinkVerb.OpenFolder, token, Folder: "data"));

            await Assert.That(asked.IsCompletedSuccessfully).IsTrue();
            await Assert.That(await asked).IsEqualTo(new LinkAnswer.Open(rig.Facts.DataRoot));
        }
    }

    /// <summary>
    /// With no tab open the page's watch reads nothing at all, and with one open it names no
    /// conversation until an update is held.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The listener stays up while the background runs</b> (69 d), and its watch read the
    /// sessions and every connected app's own records once a second for as long, with no tab open
    /// and nothing to install.
    /// </para>
    /// <para>
    /// <b>Red with the first <c>if</c> of <c>WatchOnceAsync</c> taken out</b>: five peeks and
    /// not none. <b>And with <c>unnamed.State is UpdateHoldState.None</c> taken out of
    /// <c>ReadHoldsAsync</c></b>: a named read while nothing is held.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheWatchReadsNothingWithNoTabOpenAndNamesNobodyWithNoUpdateHeld()
    {
        var holds = new CountedHolds();

        await using var rig = await PageRig.CreateAsync(holds: holds);

        _ = await rig.HandOutAsync(PageKind.Update);

        rig.Clock.Advance(PageService.HoldsWatchPeriod * 5);

        await Assert.That(rig.Sessions.Peeks).IsEqualTo(0);
        await Assert.That(holds.Unnamed).IsEqualTo(0);
        await Assert.That(holds.Named).IsEqualTo(0);

        using var stream = await rig.StreamAsync(rig.Gate.Root, 1, "update");

        await Assert.That(await DashboardTests.StateContainingAsync(stream, "No update is waiting")).IsNotNull();

        rig.Clock.Advance(PageService.HoldsWatchPeriod);

        await Assert.That(await WaitForAsync(() => rig.Sessions.Peeks > 0)).IsTrue().Because("the arm would hold nothing if the watch never ran");
        await Assert.That(holds.Unnamed).IsGreaterThan(0);
        await Assert.That(holds.Named).IsEqualTo(0);

        // Held, and the names are read for the tab that shows them.
        holds.Snapshot = Held();
        rig.Clock.Advance(PageService.HoldsWatchPeriod);

        await Assert.That(await DashboardTests.StateContainingAsync(stream, "Fix the <checkout> total")).IsNotNull();
        await Assert.That(holds.Named).IsGreaterThan(0);
    }

    /// <summary>A tab's first state never lands after a newer one that was sent while it was drawn.</summary>
    /// <remarks>
    /// <para>
    /// <b>The order is forced and not timed</b>: a draw reads what holds the update first and
    /// where updates come from after it, and the second of those moves the clock here, so the
    /// watch finds a new version and sends it with the first state half drawn. That holds while the
    /// watch's pass runs on the thread that moves the clock: with the pass made asynchronous this
    /// passed with its repair taken out, seen 2026-12-28.
    /// </para>
    /// <para>
    /// <b>Red with <c>SendFirstStateAsync(stream)</c> put back to
    /// <c>stream.Send(StateFor(stream))</c></b> in <c>PageService.StreamAsync</c>: the first state
    /// read names 9.9.9 and the one after it does not, which is what the tab went on showing.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ATabsFirstStateNeverLandsAfterANewerOne()
    {
        var holds = new CountedHolds();

        await using var rig = await PageRig.CreateAsync(holds: holds);

        _ = await rig.HandOutAsync(PageKind.Update);

        holds.AtTheNextWatch = () =>
        {
            holds.Snapshot = Held();
            rig.Clock.Advance(PageService.HoldsWatchPeriod);
        };

        using var stream = await rig.StreamAsync(rig.Gate.Root, 1, "update");

        var first = await stream.NextNamedAsync(PageEvents.State);
        var second = await stream.NextNamedAsync(PageEvents.State);

        await Assert.That(first!.Member("html")).DoesNotContain("9.9.9").Because("the state half drawn when the version came is sent before the one that names it");
        await Assert.That(second!.Member("html")).Contains("9.9.9");
    }

    /// <summary>
    /// A tab on a quiet PC is told of each later check for updates, and the storage page of a
    /// measurement that found the same sizes, with what its script needs to count the age on.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Red with <c>|| wordsChanged</c> taken out of <c>WatchOnceAsync</c></b>: no state follows
    /// the later check, and the first wait ends without one.
    /// </para>
    /// <para>
    /// <b>Red with the <c>else if (measured is not null)</c> of <c>RunMeasurementsAsync</c> taken
    /// out</b>: no state follows the second measurement, and the storage page goes on naming the
    /// first.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AnOpenTabIsToldOfALaterCheckAndOfALaterMeasurementThatFoundTheSame()
    {
        var holds = new NothingHolds();

        await using var rig = await PageRig.CreateAsync(holds: holds);

        rig.Folders.Folders = [new SessionFolder(CensusPageSessions.IdOf(DashboardTests.CheckoutRounding), DashboardTests.CheckoutRounding, 1024 * 1024)];

        _ = await PageRig.GetAsync(await rig.HandOutAsync());

        using (var home = await rig.StreamAsync(rig.Gate.Root, 1))
        {
            await Assert.That(await DashboardTests.StateContainingAsync(home, LastChecked(DateTimeOffset.UnixEpoch))).IsNotNull();

            // What the first seconds of a watch find new is out of the way before the check.
            rig.Clock.Advance(PageService.HoldsWatchPeriod * 2);

            var later = DateTimeOffset.UnixEpoch + TimeSpan.FromMinutes(10);

            holds.Watching = holds.Watching with { LastCheck = later };
            rig.Clock.Advance(PageService.HoldsWatchPeriod);

            await Assert.That(await DashboardTests.StateContainingAsync(home, LastChecked(later))).IsNotNull();
        }

        // The storage page, in a tab of its own.
        _ = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Storage));

        using var storage = await rig.StreamAsync(rig.Gate.Root, 2, "storage");

        await Assert.That(await DashboardTests.StateContainingAsync(storage, "Measured at " + PageWords.ClockToTheSecond(DateTimeOffset.UnixEpoch))).IsNotNull();

        // A measurement of the same sizes, held until the load that asked for it is answered, so
        // that no other state can carry it.
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var at = DateTimeOffset.UnixEpoch + TimeSpan.FromSeconds(30);

        rig.Folders.Hold = hold;
        rig.Folders.At = at;

        _ = await PageRig.GetAsync(rig.Root + "storage?tab=2");

        rig.Folders.Hold = null;
        hold.SetResult();

        var words = "Measured at " + PageWords.ClockToTheSecond(at);
        var measured = await DashboardTests.StateContainingAsync(storage, words);

        await Assert.That(measured).IsNotNull();
        await Assert.That(measured!).Contains(string.Create(
            CultureInfo.InvariantCulture,
            $"<span data-measured-at=\"{at.ToUnixTimeMilliseconds()}\" data-fresh-for=\"{(long)SessionTimes.FolderSizesFreshFor.TotalMilliseconds}\" data-words=\"{words}\">{words}.</span>"));
    }

    /// <summary>
    /// Every state carries the words of the bar at the top, which stands outside the part a state
    /// replaces, and those words carry the date once the day BrowserAI started has passed.
    /// </summary>
    /// <remarks>
    /// <b>Red with the <c>running</c> member taken out of <c>PageService.StateFor</c></b>: the
    /// read of it finds no such member. A tab left open past midnight went on saying a bare time.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryStateCarriesTheWordsOfTheBarAtTheTop()
    {
        await using var rig = await PageRig.CreateAsync();

        var page = (await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Install))).Body;
        var today = PageContent.RunningWords(rig.Facts, rig.Clock.GetUtcNow());

        await Assert.That(page).Contains("<span id=\"running\">" + PageContent.Text(today) + "</span>");

        using var stream = await rig.StreamAsync(rig.Gate.Root, 1, "install");

        await Assert.That((await stream.NextNamedAsync(PageEvents.State))!.Member("running")).IsEqualTo(today);
        await Assert.That(PageContent.RunningWords(rig.Facts, rig.Clock.GetUtcNow() + TimeSpan.FromDays(1))).IsNotEqualTo(today);
    }

    /// <summary>The sentence about a read of the sessions that failed goes once a read has worked.</summary>
    /// <remarks>
    /// <b>Red with the two lines that set the note in <c>ReadSessionsAsync</c> put back under the
    /// failure alone</b>: the sentence stands above a list that was read well, for as long as the
    /// background runs.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheSentenceAboutAFailedReadOfTheSessionsGoesOnceAReadHasWorked()
    {
        const string Unread = "BrowserAI could not read its conversations and sessions.";

        await using var rig = await PageRig.CreateAsync();

        rig.Sessions.Snapshot = DashboardTests.Busy();
        rig.Sessions.Failure = new IOException("The disk did not answer.");

        await Assert.That((await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Sessions))).Body).Contains(Unread);
        await Assert.That((await PageRig.GetAsync(rig.Root + "?tab=1")).Body).Contains(Unread);

        rig.Sessions.Failure = null;

        await Assert.That((await PageRig.GetAsync(rig.Root + "sessions?tab=1")).Body).DoesNotContain(Unread);
        await Assert.That((await PageRig.GetAsync(rig.Root + "?tab=1")).Body).DoesNotContain(Unread);
    }

    /// <summary>
    /// The sentence about the last change of an app, and the one about an install that was
    /// refused, are there for the tab that asked and gone from the page once it is loaded again.
    /// </summary>
    /// <remarks>
    /// <b>Red with the call to <c>LetGoOfTheLastNote</c> taken out of <c>BeforeDrawingAsync</c></b>:
    /// each page still says it at the next load, days later, and neither says when it was.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheSentenceAboutTheLastChangeIsGoneFromAPageLoadedAgain()
    {
        const string Said = "class=\"note said\"";
        const string Refusal = "A call is still running, so nothing was installed.";

        var holds = new CountedHolds { Snapshot = Held(), Refusal = Refusal };

        await using var rig = await PageRig.CreateAsync(registration: new FakeRegistration { State = DashboardTests.Apps() }, holds: holds);

        _ = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Setup));

        using (var setup = await rig.StreamAsync(rig.Gate.Root, 1, "setup"))
        {
            await Assert.That(await DashboardTests.StateContainingAsync(setup, "Read at")).IsNotNull();
            await Assert.That((await rig.ActAsync("""{"action":"register","client":"codex"}""")).Status).IsEqualTo(204);

            await Assert.That(await DashboardTests.StateContainingAsync(setup, "BrowserAI is set up for all your Codex projects.")).IsNotNull();
        }

        await Assert.That((await PageRig.GetAsync(rig.Root + "setup?tab=1")).Body).DoesNotContain(Said);

        _ = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Update));

        using (var update = await rig.StreamAsync(rig.Gate.Root, 2, "update"))
        {
            await Assert.That((await rig.ActAsync("""{"action":"install-now","version":"9.9.9"}""")).Status).IsEqualTo(204);
            await Assert.That(await DashboardTests.StateContainingAsync(update, Refusal)).IsNotNull();
        }

        var again = await PageRig.GetAsync(rig.Root + "update?tab=2");

        await Assert.That(again.Body).Contains("Update 9.9.9 is ready to install");
        await Assert.That(again.Body).DoesNotContain(Refusal);
    }

    /// <summary>
    /// A tab that connects while the names of what holds the update are slow is told what the watch
    /// has read since, and never what it had read itself before that.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-12-28.</b> The read a tab began before a version changed ended after the
    /// watch's second that found the new one, and what ended last was kept. The watch compares with
    /// what it last saw itself, so nothing was sent after it: every tab went on showing the older
    /// version until the next change.
    /// </para>
    /// <para>
    /// <b>Red with the <c>if (began &gt; _holdsKept)</c> of <c>PageService.RefreshHoldsAsync</c>
    /// taken out</b>: the second state names 9.9.9.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ATabThatConnectsWhileTheNamesAreSlowIsNotToldWhatHeldTheUpdateBefore()
    {
        var holds = new CountedHolds { Snapshot = Held() };

        await using var rig = await PageRig.CreateAsync(holds: holds);

        _ = await rig.HandOutAsync(PageKind.Update);

        using var open = await rig.StreamAsync(rig.Gate.Root, 1, "update");

        await Assert.That(await DashboardTests.StateContainingAsync(open, "9.9.9")).IsNotNull();

        // The watch has seen 9.9.9, and its next second is 400 ms away when the same tab connects
        // again, as it does after its connection was lost.
        rig.Clock.Advance(PageService.HoldsWatchPeriod);

        var untilTheWatch = TimeSpan.FromMilliseconds(400);

        rig.Clock.Advance(PageService.HoldsWatchPeriod - untilTheWatch);

        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var named = holds.Named;

        holds.Hold = hold;

        // Not awaited: the first bytes of a stream are its first state, which waits for the names.
        var connecting = rig.StreamAsync(rig.Gate.Root, 1, "update");

        await Assert.That(await WaitForAsync(() => holds.Named > named)).IsTrue();

        // A newer version, which the watch finds while that tab still waits for its names.
        holds.Hold = null;
        holds.Snapshot = Held() with { Version = "9.9.10" };
        rig.Clock.Advance(untilTheWatch);

        await Assert.That(await PastThePatienceAsync(rig.Clock, connecting)).IsTrue();

        using var again = await connecting;
        var sent = again.NextNamedAsync(PageEvents.State);

        await Assert.That(await PastThePatienceAsync(rig.Clock, sent)).IsTrue();
        await Assert.That((await sent)!.Member("html")).Contains("Update 9.9.10 is ready");

        var first = again.NextNamedAsync(PageEvents.State);

        await Assert.That(await PastThePatienceAsync(rig.Clock, first)).IsTrue();
        await Assert.That((await first)!.Member("html")).Contains("Update 9.9.10 is ready").Because("the tab's own read began before the watch's, which found the newer version");

        hold.SetResult();
    }

    /// <summary>
    /// The tab a trace's link opened says that BrowserAI is busy when the trace is not in at once,
    /// asks again by itself, and is sent on to the trace once it is in; asking again starts no
    /// second opening.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-12-28.</b> A trace's folder is listed on the file-system thread, behind
    /// whatever it is doing, and until then the tab stayed blank.
    /// </para>
    /// <para>
    /// <b>Red with the <c>if (!await InPatienceAsync(opening))</c> of
    /// <c>PageService.OpenTraceAsync</c> taken out</b>: the tab is not answered while the opening
    /// is held, and the first assertion fails once its hang detector is out. <b>And with
    /// <c>OpeningOf</c> starting an opening every time</b>: two openings and not one.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ATracesTabSaysThatBrowserAiIsBusyAndThenOpensTheTrace()
    {
        const string Viewer = "http://127.0.0.1:1/token/name/index.html";

        var hold = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var openings = 0;

        await using var rig = await PageRig.CreateAsync(opensTrace: (_, _) =>
        {
            _ = Interlocked.Increment(ref openings);
            return hold.Task;
        });

        rig.Sessions.Snapshot = ConversationsMapTests.Mixed(traces: true);
        _ = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Sessions));

        var trace = rig.Sessions.Snapshot.Servers.SelectMany(static server => server.Sessions).SelectMany(static session => session.Traces).First();

        Task<RawHttpAnswer> followAsync() => RawHttp.SendAsync(rig.Gate.Port, RawHttp.Get(
            rig.Gate.Port, $"/{rig.Gate.Token}/trace?id={trace.Id}", $"Host: {rig.Gate.Host}", "Sec-Fetch-Site: same-origin", "Sec-Fetch-Mode: navigate", "Sec-Fetch-Dest: document"));

        for (var time = 0; time < 2; time++)
        {
            var asked = followAsync();

            await Assert.That(await PastThePatienceAsync(rig.Clock, asked)).IsTrue().Because("the tab stays blank until it is answered");

            var waiting = await asked;

            await Assert.That(waiting.Status).IsEqualTo(200).Because(waiting.Raw);
            await Assert.That(waiting.Header("Content-Type")).IsEqualTo("text/html; charset=utf-8");
            await Assert.That(waiting.Body).Contains("<meta http-equiv=\"refresh\" content=\"1\">");
            await Assert.That(waiting.Body).Contains("This tab opens the trace as soon as BrowserAI gets to it.");
        }

        await Assert.That(Volatile.Read(ref openings)).IsEqualTo(1).Because("each time the tab asked again would otherwise stand in the same line");

        hold.SetResult(Viewer);

        var opened = await followAsync();

        await Assert.That(opened.Status).IsEqualTo(303).Because(opened.Raw);
        await Assert.That(opened.Header("Location")).IsEqualTo(Viewer);
    }

    /// <summary>
    /// The time zone every time on the page is written in is read before a page is drawn, and once a
    /// second while a tab is open.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-12-28.</b> The page writes a time with <c>ToLocalTime</c>, in the zone .NET
    /// keeps until it is told to drop it, and a run cannot change this machine's zone, so the arm
    /// holds that the page asks. That asking drops the zone .NET kept is
    /// <c>SessionTimeZoneTests</c>' to hold.
    /// </para>
    /// <para>
    /// <b>Red with <c>_ = Zone();</c> taken out of <c>PageService.BeforeDrawingAsync</c></b>, at the
    /// first assertion, <b>and out of <c>WatchOnceAsync</c></b>, at the last.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ThePageAsksForTheTimeZoneBeforeADrawAndWhileATabIsOpen()
    {
        var asked = 0;

        await using var rig = await PageRig.CreateAsync(zone: () =>
        {
            _ = Interlocked.Increment(ref asked);
            return TimeZoneInfo.Utc;
        });

        _ = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Install));

        await Assert.That(Volatile.Read(ref asked)).IsGreaterThan(0);

        using var stream = await rig.StreamAsync(rig.Gate.Root, 1, "install");

        await Assert.That(await stream.NextNamedAsync(PageEvents.State)).IsNotNull();

        var before = Volatile.Read(ref asked);

        rig.Clock.Advance(PageService.HoldsWatchPeriod);

        await Assert.That(await WaitForAsync(() => Volatile.Read(ref asked) > before)).IsTrue().Because("a tab left open would name the hours of the place the PC has left");
    }

    /// <summary>What the home says of the last check for updates, at a moment of the clock's first day.</summary>
    private static string LastChecked(DateTimeOffset at) => $"BrowserAI last checked GitHub releases at {PageWords.When(at, DateTimeOffset.UnixEpoch)}.";

    /// <summary>An update one conversation holds, which a named read calls by its title.</summary>
    private static UpdateHoldSnapshot Held() => new(
        DateTimeOffset.UnixEpoch,
        UpdateHoldState.Held,
        "9.9.9",
        [],
        [],
        [
            new HoldingRelay("claude-code 2.1.300", @"C:\Code\acme-shop", DateTimeOffset.UnixEpoch.AddDays(1), CallInFlight: false, RelayReconnect.McpReconnect)
            {
                ClientName = KnownClients.ClaudeCode,
                ClientVersion = "2.1.300",
            },
        ]);

    /// <summary>
    /// Moves the page's clock on by its patience until what was asked has ended.
    /// </summary>
    /// <param name="clock">The page's clock.</param>
    /// <param name="asked">What was asked.</param>
    /// <returns>Whether it ended within the hang detector, which no clock of the page's moves.</returns>
    private static Task<bool> PastThePatienceAsync(ManualClock clock, Task asked) =>
        WaitForAsync(() =>
        {
            if (asked.IsCompleted)
            {
                return true;
            }

            clock.Advance(ProcessBounds.PageReadPatience);
            return false;
        });

    /// <summary>Waits for a condition, as a hang detector, and never as a promptness claim.</summary>
    private static Task<bool> WaitForAsync(Func<bool> condition) => WaitForAsync(() => Task.FromResult(condition()));

    private static async Task<bool> WaitForAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + TestDefaults.InProcessHang;

        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                return false;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }

        return true;
    }

    /// <summary>A listener's memory whose every write waits until the arm lets go.</summary>
    private sealed class HeldMemory : IPageListenerMemory
    {
        public TaskCompletionSource Hold { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>The tab number of each write that ended, in the order they did.</summary>
        public ConcurrentQueue<int> Written { get; } = new();

        public Task<PageListenerRecall> ReadAsync() => Task.FromResult(new PageListenerRecall(null, 0));

        public async Task WriteAsync(int port, int tab)
        {
            await Hold.Task;
            Written.Enqueue(tab);
        }
    }

    /// <summary>What holds the update, as the arm sets it, and how often it was read with names and without.</summary>
    private sealed class CountedHolds : IUpdateHolds
    {
        private Action? _atTheNextWatch;
        private int _named;
        private int _unnamed;

        public UpdateHoldSnapshot Snapshot { get; set; } = UpdateHoldSnapshot.Nothing(DateTimeOffset.UnixEpoch);

        /// <summary>A named read nobody has let finish yet: while it is set, every named read waits on it.</summary>
        public TaskCompletionSource? Hold { get; set; }

        /// <summary>What an install-now is refused with.</summary>
        public string Refusal { get; init; } = "No update is downloaded and waiting, so there is nothing to install.";

        /// <summary>Runs once, inside the next read of where updates come from.</summary>
        public Action? AtTheNextWatch
        {
            set => Volatile.Write(ref _atTheNextWatch, value);
        }

        public int Named => Volatile.Read(ref _named);

        public int Unnamed => Volatile.Read(ref _unnamed);

        public async Task<UpdateHoldSnapshot> ReadAsync()
        {
            _ = Interlocked.Increment(ref _named);

            if (Hold is { } hold)
            {
                await hold.Task;
            }

            var snapshot = Snapshot;

            return snapshot with { Relays = [.. snapshot.Relays.Select(static relay => relay with { Label = new ConversationName("Fix the <checkout> total", IsTitle: true) })] };
        }

        public UpdateHoldSnapshot ReadCountdown()
        {
            _ = Interlocked.Increment(ref _unnamed);
            return Snapshot;
        }

        public Task<string?> InstallNowAsync(string version, CancellationToken cancellationToken) => Task.FromResult<string?>(Refusal);

        public UpdateWatch Watch()
        {
            Interlocked.Exchange(ref _atTheNextWatch, null)?.Invoke();

            return new UpdateWatch(UpdateChecks.Checking, UpdateSourceKind.GitHubReleases, null, null, DateTimeOffset.UnixEpoch);
        }
    }
}
