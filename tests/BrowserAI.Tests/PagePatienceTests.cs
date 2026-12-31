// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using BrowserAI.Page;
using BrowserAI.Proxy;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// What the page does while something it reads or writes takes long: a start gets its address at
/// once, a page is drawn from memory, and an open tab is told the newest state last.
/// </summary>
/// <remarks>
/// Every creation, move, deletion and listing of the process runs on one thread, in order, so a
/// long one stands before whatever comes after it. A start of BrowserAI that is not answered
/// within <see cref="ProcessBounds.PersonStartHungBound"/> ends the background with every
/// browser, so nothing a start or a page waits for may wait on that thread. What is slow here is a
/// stand-in that the test holds, and the page's patience runs on the rig's own clock.
/// </remarks>
internal sealed class PagePatienceTests
{
    /// <summary>
    /// Another program can keep the record of the page's address from being written. Switching agents' own code off does
    /// not wait for that, because it has to work at once.
    /// </summary>
    [Test]
    public async Task SwitchingAgentsOwnCodeOffDoesNotWaitForTheRecordOfThePagesAddress()
    {
        var memory = new HeldMemory();
        using var logs = new CapturingLoggerProvider();

        await using var rig = await PageRig.CreateAsync(logs: logs, memory: memory);

        var setting = OwnCodeSwitch.In(rig.Facts.DataRoot);

        try
        {
            await setting.SwitchAsync(on: true);
            await Assert.That((await setting.ReadAsync()).On).IsTrue();

            var address = rig.HandOutAsync(PageKind.Setup);

            await Assert.That(await PastThePatienceAsync(rig.Clock, address)).IsTrue();
            _ = await address;

            // A virus scanner can have the switch open for longer than BrowserAI waits for it. The page says so then, and a
            // person clicks again.
            await WaitUntilAsync(
                async () =>
                {
                    var said = turned();

                    await Assert.That((await rig.ActAsync("""{"action":"own-code","on":"false"}""")).Status).IsEqualTo(204);

                    return await WaitForAsync(() => turned() > said) && !(await setting.ReadAsync()).On;
                },
                "agents could still run their own code while the record of the page's address was held up");

            await Assert.That(memory.Written.IsEmpty).IsTrue();
        }
        finally
        {
            memory.Hold.SetResult();
        }

        int turned() => logs.Records.Count(static record => record.EventId.Id is 7025);
    }

    /// <summary>What a session's page says of the first conversation of <see cref="PageBoardTests.Busy"/> once it is named.</summary>
    private static readonly string Named = PageContent.Text("Fix the <checkout> total");

    /// <summary>
    /// A start gets its address while the record of that address is still being written. The records
    /// are written one after the other, the newest last, before the page has ended.
    /// </summary>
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
    /// A start gets its address while the record of the last one cannot be read. The page listens on a port
    /// that Windows picks then.
    /// </summary>
    [Test]
    public async Task AStartIsHandedItsAddressWhileTheRecordOfTheLastOneIsNotRead()
    {
        var memory = new HeldMemory { ReadHold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };

        memory.Hold.SetResult();

        await using var rig = await PageRig.CreateAsync(memory: memory);

        try
        {
            var handed = rig.HandOutAsync();

            await Assert.That(await PastThePatienceAsync(rig.Clock, handed)).IsTrue().Because("a start that gets no answer ends the background with every browser");
            await Assert.That(await handed).IsEqualTo(rig.Root + "?tab=1");
            await Assert.That((await PageRig.GetAsync(await handed)).Status).IsEqualTo(200);
        }
        finally
        {
            memory.ReadHold.SetResult();
        }

        // What the late read brings changes nothing for the listener that is up.
        await Assert.That(await rig.HandOutAsync()).IsEqualTo(rig.Root + "?tab=2");
    }

    /// <summary>
    /// On an overloaded PC the record of the last page can take seconds to read. The page waits for it, because another
    /// address would cost the person every open tab, every bookmark and what the browser was told to always allow.
    /// </summary>
    [Test]
    public async Task ARecordThatIsReadAfterTenSecondsStillGivesThePageItsOldPlace()
    {
        var memory = new HeldMemory { ReadHold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };

        memory.Hold.SetResult();

        await using var rig = await PageRig.CreateAsync(memory: memory);

        try
        {
            var handed = rig.HandOutAsync();

            await WaitUntilAsync(() => rig.Clock.UntilTheNewestTimerFires() == ProcessBounds.PageRecallPatience, "the page did not wait for its record");
            rig.Clock.Advance(TimeSpan.FromSeconds(10));
            memory.ReadHold.SetResult();

            await Assert.That(await handed.WaitAsync(TestDefaults.InProcessHang)).IsEqualTo(rig.Root + "?tab=41");
        }
        finally
        {
            _ = memory.ReadHold.TrySetResult();
        }
    }

    /// <summary>An update and an uninstall wait for the background's end, so nobody waits for an address that is of no use then.</summary>
    /// <param name="told">Whether the page is told of the stop, or only ended.</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AStopDoesNotWaitForTheRecordOfTheLastPage(bool told)
    {
        var memory = new HeldMemory { ReadHold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };

        memory.Hold.SetResult();

        await using var rig = await PageRig.CreateAsync(memory: memory);

        try
        {
            var handed = rig.Page.HandOutAsync(PageKind.Status);

            await WaitUntilAsync(() => rig.Clock.UntilTheNewestTimerFires() == ProcessBounds.PageRecallPatience, "the page did not wait for its record");

            if (told)
            {
                rig.Page.Tell("BrowserAI stops.");
            }
            else
            {
                await rig.Page.DisposeAsync().AsTask().WaitAsync(TestDefaults.InProcessHang);
            }

            await Assert.That(await handed.WaitAsync(TestDefaults.InProcessHang)).IsNull();
        }
        finally
        {
            memory.ReadHold.SetResult();
        }
    }

    /// <summary>
    /// A page is drawn from memory while the read of the sessions takes long, the read's result
    /// follows once it is in, and no second read runs beside the first.
    /// </summary>
    [Test]
    public async Task APageIsDrawnFromMemoryWhileTheReadOfTheSessionsTakesLong()
    {
        await using var rig = await PageRig.CreateAsync();

        rig.Sessions.Snapshot = PageBoardTests.Busy();

        var address = await rig.HandOutAsync(PageKind.Sessions);
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        rig.Sessions.Hold = hold;

        var asked = PageRig.GetAsync(address);

        await Assert.That(await PastThePatienceAsync(rig.Clock, asked)).IsTrue().Because("the browser's tab stays blank until the page is answered");

        var drawn = await asked;

        await Assert.That(drawn.Status).IsEqualTo(200).Because(drawn.Raw);
        await Assert.That(drawn.Body).Contains("checkout-rounding").Because("the background knows its sessions without reading anything");
        await Assert.That(drawn.Body).DoesNotContain(Named).Because("this conversation has never been named, so the arm would hold nothing if it were");

        // Two refreshes while the read runs make one more read after it, and not two at once.
        var reads = rig.Sessions.Reads;

        await Assert.That((await rig.ActAsync("""{"action":"refresh-sessions"}""")).Status).IsEqualTo(204);
        await Assert.That((await rig.ActAsync("""{"action":"refresh-sessions"}""")).Status).IsEqualTo(204);
        await Assert.That(rig.Sessions.Reads).IsEqualTo(reads);

        // Once the read is in, the open tab is sent the conversation's name.
        using var stream = await rig.StreamAsync(rig.Gate.Root, 1, "sessions");

        rig.Sessions.Hold = null;
        hold.SetResult();

        await Assert.That(await PageBoardTests.StateContainingAsync(stream, "Fix the <checkout> total")).IsNotNull();
        await Assert.That(await WaitForAsync(() => rig.Sessions.Reads == reads + 1)).IsTrue();

        // A later slow read keeps the name the last one found.
        var late = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        rig.Sessions.Hold = late;

        var again = PageRig.GetAsync(rig.Root + "sessions?tab=1");

        await Assert.That(await PastThePatienceAsync(rig.Clock, again)).IsTrue();
        await Assert.That((await again).Body).Contains(Named);

        late.SetResult();
    }

    /// <summary>
    /// The update page is drawn with BrowserAI's own words for each conversation while the names of
    /// what holds the update take long, and the names are there once they are in.
    /// </summary>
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

    /// <summary>
    /// Where every read of the names takes longer than the page waits, an open tab shows the names of the last one
    /// that ended.
    /// </summary>
    [Test]
    public async Task TheNamesOfAReadThatEndedLateAreOnThePageWhileTheNextOneIsAsSlow()
    {
        static TaskCompletionSource slow() => new(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = slow();
        var second = slow();
        var held = Held();
        var holds = new CountedHolds { Snapshot = held with { Relays = [.. held.Relays.Select(static relay => relay with { Id = "a" })] }, Hold = first };

        await using var rig = await PageRig.CreateAsync(holds: holds);

        try
        {
            var asked = PageRig.GetAsync(await rig.HandOutAsync(PageKind.Update));

            await Assert.That(await PastThePatienceAsync(rig.Clock, asked)).IsTrue();
            await Assert.That((await asked).Body).DoesNotContain(Named);

            using var stream = await rig.StreamAsync(rig.Gate.Root, 1, "update");

            holds.Hold = second;
            first.SetResult();

            // The watch starts the second read and does not wait for its end.
            await Assert.That(await WaitForAsync(() =>
            {
                rig.Clock.Advance(ProcessBounds.PageReadPatience);
                return holds.Named is 2 && rig.Page.View(PageKind.Update).Holds?.Relays is [{ Label: not null }];
            })).IsTrue();

            await Assert.That(await PageBoardTests.StateContainingAsync(stream, "Fix the <checkout> total")).IsNotNull();
            await Assert.That(holds.Named).IsEqualTo(2);
        }
        finally
        {
            _ = first.TrySetResult();
            second.SetResult();
        }
    }

    /// <summary>
    /// Two reads of the names can run at once, and the one that began first can end last. A conversation that was
    /// renamed between them keeps its new name, also while a later read takes longer than the page waits.
    /// </summary>
    [Test]
    public async Task ANameOfAnOlderReadDoesNotComeBack()
    {
        static UpdateHoldSnapshot named(string name) => Held() with { Relays = [.. Held().Relays.Select(relay => relay with { Id = "a", Label = new ConversationName(name, IsTitle: true) })] };

        var clock = new ManualClock();
        var source = new HeldNames { Unnamed = Held() with { Relays = [.. Held().Relays.Select(static relay => relay with { Id = "a" })] } };
        var holds = new ShownHolds(source, new PagePatience(clock), NullLogger.Instance);

        var older = holds.RefreshAsync();
        var newer = holds.RefreshAsync();

        source.Reads[1].SetResult(named("Renamed"));
        await newer;
        source.Reads[0].SetResult(named("As it was"));
        await older;

        await Assert.That(holds.Last!.Relays.Single().Label?.Text).IsEqualTo("Renamed");

        var slow = holds.RefreshAsync();

        await Assert.That(source.Reads.Count).IsEqualTo(3);
        await Assert.That(await PastThePatienceAsync(clock, slow)).IsTrue();
        await Assert.That(holds.Last!.Relays.Single().Label?.Text).IsEqualTo("Renamed");

        source.Reads[2].SetResult(named("Renamed again"));
        await Assert.That(await WaitForAsync(async () =>
        {
            // The names of a read that ended late are the newest there are.
            var asked = holds.RefreshAsync();

            await PastThePatienceAsync(clock, asked);
            return holds.Last!.Relays.Single().Label?.Text is "Renamed again";
        })).IsTrue();
    }

    /// <remarks>A link's start gives up after ten seconds, and the file-system thread can be busy for longer.</remarks>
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
    /// With no tab open the page's watch reads nothing, and with one open it names no conversation
    /// until an update is held.
    /// </summary>
    /// <remarks>
    /// The listener stays up as long as the background runs, so a watch that read without a tab
    /// would read every connected app's records once a second for nobody.
    /// </remarks>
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

        await Assert.That(await PageBoardTests.StateContainingAsync(stream, "No update is waiting")).IsNotNull();

        rig.Clock.Advance(PageService.HoldsWatchPeriod);

        await Assert.That(await WaitForAsync(() => rig.Sessions.Peeks > 0)).IsTrue().Because("the arm would hold nothing if the watch never ran");
        await Assert.That(holds.Unnamed).IsGreaterThan(0);
        await Assert.That(holds.Named).IsEqualTo(0);

        // Held, so the names are read for the tab that shows them.
        holds.Snapshot = Held();
        rig.Clock.Advance(PageService.HoldsWatchPeriod);

        await Assert.That(await PageBoardTests.StateContainingAsync(stream, "Fix the <checkout> total")).IsNotNull();
        await Assert.That(holds.Named).IsGreaterThan(0);
    }

    /// <remarks>
    /// The order is forced and not timed: a draw reads what holds the update first and where updates
    /// come from second. The second read moves the clock here, so the watch finds and sends a new
    /// version with the first state half drawn. That needs the watch's pass to run on the thread that
    /// moves the clock: with an asynchronous pass this test passes whatever the product does.
    /// </remarks>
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
    /// measurement that found the same sizes, with what its script needs to count the age.
    /// </summary>
    [Test]
    public async Task AnOpenTabIsToldOfALaterCheckAndOfALaterMeasurementThatFoundTheSame()
    {
        var holds = new NothingHolds();

        await using var rig = await PageRig.CreateAsync(holds: holds);

        rig.Folders.Folders = [new SessionFolder(OpaqueId.Of(PageBoardTests.CheckoutRounding), PageBoardTests.CheckoutRounding, 1024 * 1024)];

        _ = await PageRig.GetAsync(await rig.HandOutAsync());

        using (var home = await rig.StreamAsync(rig.Gate.Root, 1))
        {
            await Assert.That(await PageBoardTests.StateContainingAsync(home, LastChecked(DateTimeOffset.UnixEpoch))).IsNotNull();

            // What the first seconds of a watch find new is out of the way before the check.
            rig.Clock.Advance(PageService.HoldsWatchPeriod * 2);

            var later = DateTimeOffset.UnixEpoch + TimeSpan.FromMinutes(10);

            holds.Watching = holds.Watching with { LastCheck = later };
            rig.Clock.Advance(PageService.HoldsWatchPeriod);

            await Assert.That(await PageBoardTests.StateContainingAsync(home, LastChecked(later))).IsNotNull();
        }

        _ = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Storage));

        using var storage = await rig.StreamAsync(rig.Gate.Root, 2, "storage");

        await Assert.That(await PageBoardTests.StateContainingAsync(storage, "Measured at " + PageWords.ClockToTheSecond(DateTimeOffset.UnixEpoch))).IsNotNull();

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
        var measured = await PageBoardTests.StateContainingAsync(storage, words);

        await Assert.That(measured).IsNotNull();
        await Assert.That(measured!).Contains(string.Create(
            CultureInfo.InvariantCulture,
            $"<span data-measured-at=\"{at.ToUnixTimeMilliseconds()}\" data-fresh-for=\"{(long)SessionTimes.FolderSizesFreshFor.TotalMilliseconds}\" data-words=\"{words}\">{words}.</span>"));
    }

    /// <remarks>
    /// The bar stands outside the part of the page a state replaces, so without these words a tab left
    /// open past midnight would go on saying a time with no date.
    /// </remarks>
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

    [Test]
    public async Task TheSentenceAboutAFailedReadOfTheSessionsGoesOnceAReadHasWorked()
    {
        const string Unread = "BrowserAI could not read its conversations and sessions.";

        await using var rig = await PageRig.CreateAsync();

        rig.Sessions.Snapshot = PageBoardTests.Busy();
        rig.Sessions.Failure = new IOException("The disk did not answer.");

        await Assert.That((await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Sessions))).Body).Contains(Unread);
        await Assert.That((await PageRig.GetAsync(rig.Root + "?tab=1")).Body).Contains(Unread);

        rig.Sessions.Failure = null;

        await Assert.That((await PageRig.GetAsync(rig.Root + "sessions?tab=1")).Body).DoesNotContain(Unread);
        await Assert.That((await PageRig.GetAsync(rig.Root + "?tab=1")).Body).DoesNotContain(Unread);
    }

    /// <summary>
    /// The sentence about the last change of an app, and the one about a refused install, are there
    /// for the tab that asked and gone once the page is loaded again.
    /// </summary>
    [Test]
    public async Task TheSentenceAboutTheLastChangeIsGoneFromAPageLoadedAgain()
    {
        const string Said = "class=\"note said\"";
        const string Refusal = "A call is still running, so nothing was installed.";

        var holds = new CountedHolds { Snapshot = Held(), Refusal = Refusal };

        await using var rig = await PageRig.CreateAsync(registration: new FakeRegistration { State = PageBoardTests.Apps() }, holds: holds);

        _ = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Setup));

        using (var setup = await rig.StreamAsync(rig.Gate.Root, 1, "setup"))
        {
            await Assert.That(await PageBoardTests.StateContainingAsync(setup, "Read at")).IsNotNull();
            await Assert.That((await rig.ActAsync("""{"action":"register","client":"codex"}""")).Status).IsEqualTo(204);

            await Assert.That(await PageBoardTests.StateContainingAsync(setup, "BrowserAI is set up for all your Codex projects.")).IsNotNull();
        }

        await Assert.That((await PageRig.GetAsync(rig.Root + "setup?tab=1")).Body).DoesNotContain(Said);

        _ = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Update));

        using (var update = await rig.StreamAsync(rig.Gate.Root, 2, "update"))
        {
            await Assert.That((await rig.ActAsync("""{"action":"install-now","version":"9.9.9"}""")).Status).IsEqualTo(204);
            await Assert.That(await PageBoardTests.StateContainingAsync(update, Refusal)).IsNotNull();
        }

        var again = await PageRig.GetAsync(rig.Root + "update?tab=2");

        await Assert.That(again.Body).Contains("Update 9.9.9 is ready to install");
        await Assert.That(again.Body).DoesNotContain(Refusal);
    }

    /// <remarks>
    /// The tab's own read begins before the version changes and ends after the watch saw the new one.
    /// Were the read that ends last kept, every tab would show the older version until the next change,
    /// because the watch only compares with what it last saw itself.
    /// </remarks>
    [Test]
    public async Task ATabThatConnectsWhileTheNamesAreSlowIsNotToldWhatHeldTheUpdateBefore()
    {
        var holds = new CountedHolds { Snapshot = Held() };

        await using var rig = await PageRig.CreateAsync(holds: holds);

        _ = await rig.HandOutAsync(PageKind.Update);

        using var open = await rig.StreamAsync(rig.Gate.Root, 1, "update");

        await Assert.That(await PageBoardTests.StateContainingAsync(open, "9.9.9")).IsNotNull();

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

        // The watch finds a newer version while that tab still waits for its names.
        holds.Hold = null;
        holds.Snapshot = Held() with { Version = "9.9.10" };
        rig.Clock.Advance(untilTheWatch);

        await Assert.That(await PastThePatienceAsync(rig.Clock, connecting)).IsTrue();

        using var again = await connecting;

        // A state from before the newer version can still be on its way to every tab, and then comes first.
        string html;

        do
        {
            var sent = again.NextNamedAsync(PageEvents.State);

            await Assert.That(await PastThePatienceAsync(rig.Clock, sent)).IsTrue();
            html = (await sent)!.Member("html");
        }
        while (!html.Contains("Update 9.9.10 is ready", StringComparison.Ordinal));

        var first = again.NextNamedAsync(PageEvents.State);

        await Assert.That(await PastThePatienceAsync(rig.Clock, first)).IsTrue();
        await Assert.That((await first)!.Member("html")).Contains("Update 9.9.10 is ready").Because("the tab's own read began before the watch's, which found the newer version");

        hold.SetResult();
    }

    /// <summary>
    /// The tab of a trace's link says that BrowserAI is busy while the trace is not in, asks again by
    /// itself without starting a second opening, and is sent on to the trace once it is in.
    /// </summary>
    /// <remarks>
    /// A trace's folder is listed on the file-system thread, behind whatever that thread is doing.
    /// </remarks>
    [Test]
    public async Task ATracesTabSaysThatBrowserAiIsBusyAndThenOpensTheTrace()
    {
        const string Viewer = "http://127.0.0.1:1/token/name/index.html";

        var openings = new ConcurrentQueue<TaskCompletionSource<string?>>();

        await using var rig = await PageRig.CreateAsync(opensTrace: (_, _) =>
        {
            var opening = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

            openings.Enqueue(opening);
            return opening.Task;
        });

        rig.Sessions.Snapshot = ConversationsMapTests.Mixed(traces: true);
        _ = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Sessions));

        var trace = rig.Sessions.Snapshot.Sessions.SelectMany(static session => session.Traces).First();

        Task<RawHttpAnswer> followAsync() => RawHttp.SendAsync(rig.Gate.Port, RawHttp.Get(
            rig.Gate.Port, $"{rig.RootPath}trace?id={trace.Id}", $"Host: {rig.Gate.Host}", "Sec-Fetch-Site: same-origin", "Sec-Fetch-Mode: navigate", "Sec-Fetch-Dest: document"));

        for (var time = 0; time < 2; time++)
        {
            var asked = followAsync();

            await Assert.That(await PastThePatienceAsync(rig.Clock, asked)).IsTrue().Because("the tab stays blank until it is answered");

            var waiting = await asked;

            await Assert.That(waiting.Status).IsEqualTo(200).Because(waiting.Raw);
            await Assert.That(waiting.Header("Content-Type")).IsEqualTo("text/html; charset=utf-8");
            await Assert.That(waiting.Body).Contains("<meta http-equiv=\"refresh\" content=\"1\">");
            await Assert.That(waiting.Body).Contains("This tab opens the trace as soon as BrowserAI gets to it.");

            // An opening begins on a thread of its own, which can be later than the tab's answer. The first one has to be
            // that of the first request, because it is the one that ends below.
            await WaitUntilAsync(() => !openings.IsEmpty, "the page never opened the trace");
        }

        openings.First().SetResult(Viewer);

        // Only the opening of the first request ends. Had the second request made one of its own, this one would wait for
        // that or for a third, however late those begin.
        var following = followAsync();

        await WaitUntilAsync(() => following.IsCompleted || openings.Count > 1, "the tab was never answered");
        await Assert.That(openings.Count).IsEqualTo(1).Because("each time the tab asked again would otherwise stand in the same line");

        var opened = await following;

        await Assert.That(opened.Status).IsEqualTo(303).Because(opened.Raw);
        await Assert.That(opened.Header("Location")).IsEqualTo(Viewer);
    }

    /// <summary>
    /// A trace whose opening ends between two requests of its tab is shown at the next one, and a tab that
    /// opens the trace later gets an opening of its own.
    /// </summary>
    [Test]
    public async Task AnOpeningThatEndsBetweenTwoRequestsOfItsTabIsTheNextOnesAnswer()
    {
        var openings = new ConcurrentQueue<TaskCompletionSource<string?>>();

        await using var rig = await PageRig.CreateAsync(opensTrace: (_, _) =>
        {
            var opening = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

            openings.Enqueue(opening);
            return opening.Task;
        });

        rig.Sessions.Snapshot = ConversationsMapTests.Mixed(traces: true);
        _ = await PageRig.GetAsync(await rig.HandOutAsync(PageKind.Sessions));

        var trace = rig.Sessions.Snapshot.Sessions.SelectMany(static session => session.Traces).First();

        Task<RawHttpAnswer> followAsync() => RawHttp.SendAsync(rig.Gate.Port, RawHttp.Get(
            rig.Gate.Port, $"{rig.RootPath}trace?id={trace.Id}", $"Host: {rig.Gate.Host}", "Sec-Fetch-Site: same-origin", "Sec-Fetch-Mode: navigate", "Sec-Fetch-Dest: document"));

        async Task<RawHttpAnswer> pastThePatienceAsync()
        {
            var asked = followAsync();

            await Assert.That(await PastThePatienceAsync(rig.Clock, asked)).IsTrue();
            return await asked;
        }

        // An opening begins on a thread of its own, which can be later than the tab's answer.
        async Task openedAsync(int times)
        {
            await WaitUntilAsync(() => openings.Count >= times, $"the page never opened the trace for time {times.ToString(CultureInfo.InvariantCulture)}");
            await Assert.That(openings.Count).IsEqualTo(times);
        }

        await Assert.That((await pastThePatienceAsync()).Body).Contains("This tab opens the trace as soon as BrowserAI gets to it.");
        await openedAsync(1);

        // It ends while the tab waits its second. The page then arms how long it keeps the opening.
        var ended = rig.Clock.TimersCreated;

        openings.Last().SetResult("http://127.0.0.1:1/first");
        await Assert.That(await WaitForAsync(() => rig.Clock.TimersCreated > ended)).IsTrue();

        // The tab comes back at the last moment that it can, which is long after the second that the page told it to wait. The
        // clock stands still for the request: a moving one could drop the opening before a slow request gets there.
        rig.Clock.Advance(ProcessBounds.PageOpeningKept - TimeSpan.FromTicks(ManualClock.OneTick));

        var opened = await followAsync();

        await Assert.That(opened.Status).IsEqualTo(303).Because("a slow opening would otherwise start again at every request and never be shown");
        await Assert.That(opened.Header("Location")).IsEqualTo("http://127.0.0.1:1/first");
        await openedAsync(1);

        // Taken, so the next click lists the folder again.
        await Assert.That((await pastThePatienceAsync()).Status).IsEqualTo(200);
        await openedAsync(2);

        // This tab is closed before it asks again, and a later click does not get what it left behind.
        var timers = rig.Clock.TimersCreated;

        openings.Last().SetResult("http://127.0.0.1:1/second");
        await Assert.That(await WaitForAsync(() => rig.Clock.TimersCreated > timers)).IsTrue();
        rig.Clock.Advance(ProcessBounds.PageOpeningKept);

        await Assert.That((await pastThePatienceAsync()).Status).IsEqualTo(200);
        await openedAsync(3);
    }

    /// <summary>The time zone is read before a page is drawn, and once a second while a tab is open.</summary>
    /// <remarks>
    /// .NET keeps the machine's zone until it is told to drop it, and a test cannot change that zone,
    /// so this holds only that the page asks.
    /// </remarks>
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

    /// <summary>What holds an update, where a test ends each read of the names itself.</summary>
    private sealed class HeldNames : IUpdateHolds
    {
        public required UpdateHoldSnapshot Unnamed { get; init; }

        /// <summary>The reads of the names, in the order they began.</summary>
        public List<TaskCompletionSource<UpdateHoldSnapshot>> Reads { get; } = [];

        public Task<UpdateHoldSnapshot> ReadAsync()
        {
            var read = new TaskCompletionSource<UpdateHoldSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);

            Reads.Add(read);
            return read.Task;
        }

        public UpdateHoldSnapshot ReadCountdown() => Unnamed;

        public Task<string?> InstallNowAsync(string version, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

        public UpdateWatch Watch() => UpdateWatch.Unreported;
    }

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

    /// <summary>Moves the page's clock on by its patience until what was asked has ended, or the hang detector is out.</summary>
    private static Task<bool> PastThePatienceAsync(
        ManualClock clock,
        Task asked,
        [CallerArgumentExpression(nameof(asked))] string what = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0) =>
        WaitForAsync(
            () =>
            {
                if (asked.IsCompleted)
                {
                    return true;
                }

                clock.Advance(ProcessBounds.PageReadPatience);
                return false;
            },
            patience: null,
            $"{what} has ended",
            file,
            line);

    /// <summary>A listener's memory whose every write waits until the test lets go, and its reads where a test says so.</summary>
    private sealed class HeldMemory : IPageListenerMemory
    {
        public TaskCompletionSource Hold { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>While it is set, every read waits on it.</summary>
        public TaskCompletionSource? ReadHold { get; init; }

        /// <summary>The tab number of each write, in the order the writes ended.</summary>
        public ConcurrentQueue<int> Written { get; } = new();

        public async Task<PageListenerRecall> ReadAsync()
        {
            if (ReadHold is not { } hold)
            {
                return new PageListenerRecall(null, 0);
            }

            await hold.Task;
            return new PageListenerRecall(null, 40);
        }

        public async Task WriteAsync(int port, int tab, string name)
        {
            await Hold.Task;
            Written.Enqueue(tab);
        }
    }

    /// <summary>What holds the update, as the test sets it, and how often it was read with names and without.</summary>
    private sealed class CountedHolds : IUpdateHolds
    {
        private Action? _atTheNextWatch;
        private int _named;
        private int _unnamed;

        public UpdateHoldSnapshot Snapshot { get; set; } = UpdateHoldSnapshot.Nothing(DateTimeOffset.UnixEpoch);

        /// <summary>While it is set, every named read waits on it.</summary>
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
            // The hold first: a test that sees this read counted takes the hold away at once.
            var hold = Hold;

            _ = Interlocked.Increment(ref _named);

            if (hold is not null)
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
