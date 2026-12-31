// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Text.Json;
using BrowserAI.Background;
using BrowserAI.Page;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using TUnit.Assertions.Exceptions;

namespace BrowserAI.Tests;

/// <summary>
/// The home page: its counts, the way to the conversations, the live CPU and memory, and the
/// notice after an update. The tests ask the product's <see cref="PageService"/> over raw HTTP,
/// with scripted readings and a <see cref="ManualClock"/>.
/// </summary>
internal sealed class HomeTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    [Test]
    public async Task TheHomeCountsWhatRunsAndLeadsToTheConversationsByOneButtonWithNoRowListed()
    {
        await using var rig = await PageRig.CreateAsync();

        rig.Sessions.Snapshot = PageBoardTests.Busy();

        var home = await PageRig.GetAsync(await rig.HandOutAsync());

        await Assert.That(home.Status).IsEqualTo(200).Because(home.Raw);
        await Assert.That(home.Body).Contains("<div class=\"stats five\">");
        await Assert.That(home.Body).Contains("id=\"s-conversations\"");
        await Assert.That(home.Body).Contains("<b>3</b><span>Conversations</span><small><span class=\"working\"><span class=\"pulse\" aria-hidden=\"true\"></span>1 working now</span></small>");
        await Assert.That(home.Body).Contains("<b>1</b><span>Window on your screen</span>");
        await Assert.That(home.Body).Contains("<b>2</b><span>Hidden browsers</span>");
        await Assert.That(home.Body).Contains("<b>0</b><span>Browsers not open</span>");
        await Assert.That(home.Body).Contains("<b>1</b><span>Kept for later</span>");
        await Assert.That(home.Body).Contains("<a class=\"btn primary go wide\" id=\"l-conversations\" href=\"sessions?tab=1\">See the conversations and browsers");

        // No conversation is listed, and the button is the card's only link to them.
        await Assert.That(home.Body).DoesNotContain("class=\"row\"");
        await Assert.That(home.Body).DoesNotContain("id=\"l-see-all\"");
        await Assert.That(home.Body).DoesNotContain("more conversation");
        await Assert.That(home.Body).DoesNotContain(PageContent.Text("Fix the <checkout> total"));

        // The card with CPU and memory has a link of its own.
        await Assert.That(home.Body).Contains("<a class=\"more\" id=\"l-per-session\" href=\"sessions?tab=1\">Per session");
    }

    /// <summary>Without it a long label is cut off in a narrow window. No page is drawn here, so this reads the style.</summary>
    [Test]
    public async Task ALabelOfATileOnTheHomeWrapsWhereTheTileIsTooNarrow()
    {
        var rule = PageAssets.Css.Split('\n').Single(static line => line.TrimStart().StartsWith(".stats.five .stat > div > span {", StringComparison.Ordinal));

        await Assert.That(rule).Contains("white-space: normal;");
    }

    [Test]
    public async Task TheLedeSaysNoneOfThemWhenNoWindowIsOnTheScreenAndNeverThatEachIsListed()
    {
        await using var rig = await PageRig.CreateAsync();

        rig.Sessions.Snapshot = Hidden();

        var home = await PageRig.GetAsync(await rig.HandOutAsync());

        await Assert.That(home.Body).Contains("<h1>2 conversations are using BrowserAI</h1><p class=\"lede\">None of them has a browser window open on your screen.</p>");
        await Assert.That(home.Body).DoesNotContain("Each is listed below");

        // One conversation is called "it".
        rig.Sessions.Snapshot = PageBoardTests.Snapshot([], [PageBoardTests.Connection(301, "claude-code", @"C:\Code\acme-shop")]);

        var one = await PageRig.GetAsync(await rig.HandOutAsync());

        await Assert.That(one.Body).Contains("<h1>1 conversation is using BrowserAI</h1><p class=\"lede\">It has no browser window open on your screen.</p>");

        rig.Sessions.Snapshot = PageBoardTests.Busy();

        var busy = await PageRig.GetAsync(await rig.HandOutAsync());

        await Assert.That(busy.Body).Contains("<p class=\"lede\">A browser window is open on your screen.</p>");
    }

    /// <summary>That the notice was seen is kept in the data folder, so it holds for every tab and after a restart.</summary>
    [Test]
    public async Task TheAfterUpdateNoticeShowsUntilAWhatIsNewLinkIsPressedAndComesBackOnlyForANewerVersion()
    {
        await using var updated = await PageRig.CreateAsync(occasion: Occasion.AfterUpdate);

        var first = await PageRig.GetAsync(await updated.HandOutAsync());
        var second = await PageRig.GetAsync(await updated.HandOutAsync());

        await Assert.That(first.Body).Contains("Updated to BrowserAI 9.0.0");
        await Assert.That(second.Body).Contains("Updated to BrowserAI 9.0.0").Because("a second tab, after the first, still shows the notice nobody has seen");
        await Assert.That(second.Body).Contains("<button type=\"button\" id=\"b-dismiss-updated\" class=\"dismiss\" data-action=\"dismiss-notice\" aria-label=\"Dismiss this notice\" title=\"Dismiss\">");

        var record = Path.Combine(updated.Facts.DataRoot, UpdateNoticeFile.FileName);

        await Assert.That((await File.ReadAllTextAsync(record)).Trim()).IsEqualTo("9.0.0 waiting");

        // A restart before anybody looked keeps the notice.
        await using (var restarted = await PageRig.CreateAsync(facts: facts => facts with { DataRoot = updated.Facts.DataRoot }))
        {
            await Assert.That((await PageRig.GetAsync(await restarted.HandOutAsync())).Body).Contains("Updated to BrowserAI 9.0.0");
        }

        // Opening the changelog page counts as seeing it.
        var changelog = await PageRig.GetAsync(updated.Root + "changelog?tab=3");

        await Assert.That(changelog.Status).IsEqualTo(200).Because(changelog.Raw);
        await Assert.That((await PageRig.GetAsync(await updated.HandOutAsync())).Body).DoesNotContain("Updated to BrowserAI");
        await Assert.That((await File.ReadAllTextAsync(record)).Trim()).IsEqualTo("9.0.0 seen");

        // Seen stays seen after a restart, also after one that follows the same update.
        await using (var again = await PageRig.CreateAsync(occasion: Occasion.AfterUpdate, facts: facts => facts with { DataRoot = updated.Facts.DataRoot }))
        {
            await Assert.That((await PageRig.GetAsync(await again.HandOutAsync())).Body).DoesNotContain("Updated to BrowserAI");
        }

        // A newer version brings the notice back.
        await using var newer = await PageRig.CreateAsync(occasion: Occasion.AfterUpdate, facts: facts => facts with { DataRoot = updated.Facts.DataRoot, Version = "9.1.0" });

        await Assert.That((await PageRig.GetAsync(await newer.HandOutAsync())).Body).Contains("Updated to BrowserAI 9.1.0");
        await Assert.That((await File.ReadAllTextAsync(record)).Trim()).IsEqualTo("9.1.0 waiting");
    }

    [Test]
    public async Task TheNoticesDismissMarksItSeenAndTheHomeIsSentWithoutIt()
    {
        await using var rig = await PageRig.CreateAsync(occasion: Occasion.AfterUpdate);

        _ = await rig.HandOutAsync();

        using var home = await rig.StreamAsync(rig.Gate.Root, 1);

        await Assert.That(await PageBoardTests.StateContainingAsync(home, "Updated to BrowserAI 9.0.0")).IsNotNull();

        var dismissed = await rig.ActAsync("{\"action\":\"dismiss-notice\"}");

        await Assert.That(dismissed.Status).IsEqualTo(204).Because(dismissed.Raw);

        var state = await home.NextNamedAsync(PageEvents.State);

        await Assert.That(state).IsNotNull();
        await Assert.That(state!.Member("html")).DoesNotContain("Updated to BrowserAI");

        // Read through the product's reader: the record is moved into place after the 204, and a
        // plain read that meets the move throws.
        await Assert.That(await WaitForAsync(async () => await UpdateNoticeFile.ReadAsync(rig.Facts.DataRoot) is { Version: "9.0.0", Seen: true })).IsTrue();
    }

    /// <summary>
    /// Only the home page and the conversations page show the figures. Without an open tab of
    /// those, nothing is read.
    /// </summary>
    [Test]
    public async Task TheFiguresAreReadOnlyWhileATabShowsThemAndEachReadingIsSentToIt()
    {
        await using var rig = await PageRig.CreateAsync();

        rig.Usage.Reading = new UsageReading(new ProcessCounters(0, 46 * 1024 * 1024, 30 * 1024 * 1024), [], [], 4);

        // A page that does not show them.
        _ = await rig.HandOutAsync(PageKind.Storage);

        using (var storage = await rig.StreamAsync(rig.Gate.Root, 1, "storage"))
        {
            await Assert.That(await storage.NextNamedAsync(PageEvents.State)).IsNotNull();
            rig.Clock.Advance(PageService.UsageInterval * 3);
            await Assert.That(rig.Usage.Reads).IsEqualTo(0);
        }

        // The home page is drawn with a first reading.
        var address = await rig.HandOutAsync();
        var home = await PageRig.GetAsync(address);

        await Assert.That(rig.Usage.Reads).IsEqualTo(1);
        await Assert.That(home.Body).Contains("<b class=\"m-value\" data-usage=\"own\">46 MB</b>");

        using (var stream = await rig.StreamAsync(rig.Gate.Root, 2))
        {
            await Assert.That(await stream.NextNamedAsync(PageEvents.State)).IsNotNull();

            // Two seconds of CPU in two seconds, on four processors, is a quarter of the PC.
            rig.Usage.Reading = new UsageReading(new ProcessCounters(20_000_000, 47 * 1024 * 1024, 30 * 1024 * 1024), [], [], 4);
            rig.Clock.Advance(PageService.UsageInterval);

            var usage = await stream.NextNamedAsync(PageEvents.Usage);

            await Assert.That(usage).IsNotNull();

            using var data = JsonDocument.Parse(usage!.Data);

            await Assert.That(data.RootElement.GetProperty("text").GetProperty("cpu").GetString()).IsEqualTo("25.0%");
            await Assert.That(data.RootElement.GetProperty("text").GetProperty("own").GetString()).IsEqualTo("47 MB");
            await Assert.That(data.RootElement.GetProperty("charts").GetProperty("cpu").GetString()).Contains("<svg");
            await Assert.That(rig.Usage.Reads).IsEqualTo(2);
        }

        // No reading follows once the last such tab has gone.
        await Assert.That(await WaitForAsync(() => Task.FromResult(rig.Page.Tabs?.Connected is 0))).IsTrue();

        var reads = rig.Usage.Reads;

        rig.Clock.Advance(PageService.UsageInterval * 3);

        await Assert.That(rig.Usage.Reads).IsEqualTo(reads);

        // A page opened after that is drawn with what BrowserAI uses now, not with the last figures somebody saw.
        rig.Usage.Reading = new UsageReading(new ProcessCounters(20_000_000, 61 * 1024 * 1024, 30 * 1024 * 1024), [], [], 4);

        var opened = await PageRig.GetAsync(await rig.HandOutAsync());

        await Assert.That(opened.Body).Contains("<b class=\"m-value\" data-usage=\"own\">61 MB</b>");
    }

    /// <summary>
    /// Figures that are read while a state is drawn with the ones before them reach the tab after that state, or the tab would
    /// show the older ones until the next reading.
    /// </summary>
    [Test]
    public async Task FiguresThatAreReadWhileAStateIsDrawnReachTheTabAfterIt()
    {
        var registration = new FakeRegistration();
        await using var rig = await PageRig.CreateAsync(registration: registration);

        rig.Usage.Reading = new UsageReading(new ProcessCounters(0, 46 * 1024 * 1024, 0), [], [], 4);
        _ = await rig.HandOutAsync();

        registration.AtLastFollow = () =>
        {
            registration.AtLastFollow = null;
            rig.Usage.Reading = new UsageReading(new ProcessCounters(0, 61 * 1024 * 1024, 0), [], [], 4);
            rig.Clock.Advance(PageService.UsageInterval);
        };

        using var home = await rig.StreamAsync(rig.Gate.Root, 1);

        var (older, newer) = (false, false);

        while (!older || !newer)
        {
            var sent = (await home.NextAsync())?.Data ?? throw new InvalidOperationException($"The tab was not sent both figures: older {older}, newer {newer}.");
            var isOlder = sent.Contains("46 MB", StringComparison.Ordinal);

            await Assert.That(isOlder && newer).IsFalse().Because("the tab was sent the older figures after the newer ones");

            older |= isOlder;
            newer |= sent.Contains("61 MB", StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// With no tab open that shows the figures nothing is read, so the last ones can be hours old. While the reading
    /// that a page asks for is not in, the page says that it measures, and so does every other that is opened.
    /// </summary>
    [Test]
    public async Task OldFiguresAreNotShownAsTheFiguresOfNow()
    {
        const string Measuring = "<b class=\"m-value\" data-usage=\"own\">Measuring</b>";

        await using var rig = await PageRig.CreateAsync();

        rig.Usage.Reading = new UsageReading(new ProcessCounters(0, 46 * 1024 * 1024, 0), [], [], 4);

        await Assert.That((await PageRig.GetAsync(await rig.HandOutAsync())).Body).Contains("46 MB");

        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        rig.Clock.Advance(TimeSpan.FromHours(1));
        rig.Usage.Hold = hold;
        rig.Usage.Reading = new UsageReading(new ProcessCounters(0, 61 * 1024 * 1024, 0), [], [], 4);

        try
        {
            foreach (var asked in new[] { PageRig.GetAsync(await rig.HandOutAsync()), PageRig.GetAsync(rig.Root + "?tab=1") })
            {
                await Assert.That(await WaitForAsync(() =>
                {
                    rig.Clock.Advance(asked.IsCompleted ? TimeSpan.Zero : ProcessBounds.PageReadPatience);
                    return asked.IsCompleted;
                })).IsTrue();
                await Assert.That((await asked).Body).Contains(Measuring);
            }

            await Assert.That(rig.Usage.Reads).IsEqualTo(2).Because("both wait for one reading");

            var opening = rig.StreamAsync(rig.Gate.Root, 2);

            using var home = await opening;

            // The stream waits for the reading as the page does.
            var first = home.NextNamedAsync(PageEvents.State);

            await Assert.That(await WaitForAsync(() =>
            {
                rig.Clock.Advance(first.IsCompleted ? TimeSpan.Zero : ProcessBounds.PageReadPatience);
                return first.IsCompleted;
            })).IsTrue();
            await Assert.That((await first)!.Member("html")).Contains(Measuring);

            hold.SetResult();

            using var data = JsonDocument.Parse((await home.NextNamedAsync(PageEvents.Usage))!.Data);

            await Assert.That(data.RootElement.GetProperty("text").GetProperty("own").GetString()).IsEqualTo("61 MB");
            await Assert.That(PageContent.Fragment(rig.Page.View(PageKind.Status), PageKind.Status, 2, Occasion.Ordinary, Now)).Contains("61 MB");
        }
        finally
        {
            _ = hold.TrySetResult();
        }
    }

    /// <summary>
    /// A tab that a newer one replaced is sent no figures, so none are read for it, also while its browser does not
    /// answer the goodbye and its connection stands.
    /// </summary>
    [Test]
    public async Task NoFiguresAreReadForATabThatWasReplaced()
    {
        await using var rig = await PageRig.CreateAsync();

        _ = await rig.HandOutAsync();
        _ = await rig.HandOutAsync(PageKind.Changelog);

        using var home = await rig.StreamAsync(rig.Gate.Root, 1);

        await Assert.That(await home.NextNamedAsync(PageEvents.State)).IsNotNull();
        rig.Clock.Advance(PageService.UsageInterval);
        await Assert.That(await home.NextNamedAsync(PageEvents.Usage)).IsNotNull();

        // From here on nothing reads what the first tab is sent, so its goodbye is not answered.
        using var changelog = await rig.StreamAsync(rig.Gate.Root, 2, "changelog");

        await Assert.That(await changelog.NextNamedAsync(PageEvents.State)).IsNotNull();
        await Assert.That(rig.Page.Tabs!.Streams().Single().Page).IsEqualTo(PageKind.Changelog);

        // The replaced tab's readings end a moment after it was replaced.
        await Assert.That(await WaitForAsync(() =>
        {
            var reads = rig.Usage.Reads;

            rig.Clock.Advance(PageService.UsageInterval);
            return rig.Usage.Reads == reads;
        }, TestDefaults.InProcessHang)).IsTrue();

        // A home that is opened later is read for again.
        _ = await rig.HandOutAsync();

        using var again = await rig.StreamAsync(rig.Gate.Root, 3);

        await Assert.That(await again.NextNamedAsync(PageEvents.State)).IsNotNull();

        var before = rig.Usage.Reads;

        rig.Clock.Advance(PageService.UsageInterval);
        await Assert.That(rig.Usage.Reads).IsEqualTo(before + 1);

        // The replaced one goes at last, and takes nothing from the one that is there.
        home.Dispose();
        rig.Clock.Advance(PageService.UsageInterval);
        await Assert.That(await WaitForAsync(() =>
        {
            rig.Clock.Advance(PageService.UsageInterval);
            return rig.Usage.Reads > before + 3;
        })).IsTrue();
    }

    /// <summary>
    /// The notice of an update that nobody has seen is written as the background starts, and a slow disk can hold that
    /// up. A background that is stopped meanwhile waits for it, or the next one would not know of it.
    /// </summary>
    /// <remarks>A reader of the old record holds the write up, because Windows does not replace a file that is open.</remarks>
    [Test]
    public async Task ABackgroundThatStopsAtOnceKeepsTheNoticeThatNobodyHasSeen()
    {
        using var scratch = await WhileTheRecordIsReadAsync("notice-at-a-stop", async (updated, record, reader) =>
        {
            var prepared = updated.Page.PrepareAsync();

            // The background answers nobody before this returns. So it returns after its patience, not later, and without a fault.
            updated.Clock.Advance(ProcessBounds.PageReadPatience);
            await prepared.WaitAsync(TestDefaults.InProcessHang);

            var stopped = updated.Page.DisposeAsync().AsTask();

            // Long enough for a stop that waits for nothing.
            await Task.Delay(TimeSpan.FromMilliseconds(200));
            await Assert.That(stopped.IsCompleted).IsFalse().Because("the notice is not written yet");
            await reader.DisposeAsync();
            await stopped;

            await Assert.That((await File.ReadAllTextAsync(record)).Trim()).IsEqualTo("9.0.0 waiting");
        });

        await using var next = await PageRig.CreateAsync(facts: facts => facts with { DataRoot = scratch.Path });

        await Assert.That((await PageRig.GetAsync(await next.HandOutAsync())).Body).Contains("Updated to BrowserAI 9.0.0");
    }

    /// <summary>
    /// A person can dismiss the notice, or open what is new, while its record is still being written. A background that
    /// is stopped then waits for that as well, or the notice would come back.
    /// </summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ABackgroundThatStopsAtOnceKeepsThatTheNoticeWasSeen(bool opensWhatIsNew)
    {
        using var scratch = await WhileTheRecordIsReadAsync("notice-seen-at-a-stop", async (updated, record, reader) =>
        {
            var address = await pastThePatienceAsync(updated.HandOutAsync(opensWhatIsNew ? PageKind.Changelog : PageKind.Status));
            var page = await pastThePatienceAsync(PageRig.GetAsync(address));

            await Assert.That(page.Status).IsEqualTo(200);

            if (!opensWhatIsNew)
            {
                await Assert.That((await pastThePatienceAsync(updated.ActAsync("{\"action\":\"dismiss-notice\"}"))).Status).IsEqualTo(204);
            }

            var stopped = updated.Page.DisposeAsync().AsTask();

            // Long enough for a stop that waits for nothing.
            await Task.Delay(TimeSpan.FromMilliseconds(200));
            await reader.DisposeAsync();
            await stopped;

            await Assert.That((await File.ReadAllTextAsync(record)).Trim()).IsEqualTo("9.0.0 seen");

            async Task<T> pastThePatienceAsync<T>(Task<T> asked)
            {
                await Assert.That(await WaitForAsync(() =>
                {
                    updated.Clock.Advance(asked.IsCompleted ? TimeSpan.Zero : ProcessBounds.PageReadPatience);
                    return asked.IsCompleted;
                })).IsTrue();

                return await asked;
            }
        });

        await using var next = await PageRig.CreateAsync(facts: facts => facts with { DataRoot = scratch.Path });

        await Assert.That((await PageRig.GetAsync(await next.HandOutAsync())).Body).DoesNotContain("Updated to BrowserAI");
    }

    /// <summary>
    /// Runs a test against a background that starts after an update while a reader has the old record open, and answers
    /// the data root with what that background left there.
    /// </summary>
    /// <remarks>
    /// BrowserAI waits for a reader no longer than <see cref="SessionTimes.RenameBudget"/>, by a clock that no test sets.
    /// When the test's own reader was there for longer, the PC stood still, and a notice that was not written says
    /// nothing. The log tells of that write, and the test then runs again from the start. Any other failure is one.
    /// </remarks>
    /// <param name="label">What the data root is named after.</param>
    /// <param name="act">The test. It gets the background's page, the record and the reader, which it lets go of.</param>
    /// <param name="budget">How long the reader has to have been there. Only the test of this helper gives another time than BrowserAI's.</param>
    private static async Task<ScratchDirectory> WhileTheRecordIsReadAsync(string label, Func<PageRig, string, FileStream, Task> act, TimeSpan? budget = null)
    {
        var held = budget ?? SessionTimes.RenameBudget;
        var began = Stopwatch.StartNew();

        while (true)
        {
            var scratch = await ScratchDirectory.CreateAsync(label);
            var record = Path.Combine(scratch.Path, UpdateNoticeFile.FileName);

            await File.WriteAllTextAsync(record, "8.0.0 seen\n");

            using var logs = new CapturingLoggerProvider();
            var read = new Stopwatch();

            try
            {
                await using var updated = await PageRig.CreateAsync(logs: logs, occasion: Occasion.AfterUpdate, facts: facts => facts with { DataRoot = scratch.Path }, prepared: false);
                await using var reader = new FileStream(record, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.Asynchronous);

                read.Start();
                await act(updated, record, reader);
                return scratch;
            }
            catch (AssertionException) when (notWritten() && read.Elapsed > held && began.Elapsed < TestDefaults.InProcessHang)
            {
                Patience.AskedAgain("a notice whose record the test itself was reading", held);
                scratch.Dispose();
            }
            catch
            {
                scratch.Dispose();
                throw;
            }

            bool notWritten() => logs.Records.Any(static record => record.EventId.Id is 7022);
        }
    }

    /// <summary>
    /// A wrong answer in a test that holds the record is a failure, however long the PC took. Only a write that BrowserAI
    /// gave up is a reason to run such a test again.
    /// </summary>
    [Test]
    public async Task AWrongAnswerWhileTheRecordIsReadFailsTheTestAtOnce()
    {
        var runs = 0;

        _ = await Assert.That(async () =>
        {
            using var scratch = await WhileTheRecordIsReadAsync(
                "notice-wrong-answer",
                async (_, _, reader) =>
                {
                    runs++;
                    await reader.DisposeAsync();
                    await Assert.That(runs).IsEqualTo(0);
                },
                budget: TimeSpan.Zero);
        }).Throws<AssertionException>();

        await Assert.That(runs).IsEqualTo(1);
    }

    [Test]
    public async Task AReadingThatFailsIsLoggedAndTheFiguresStay()
    {
        using var logs = new CapturingLoggerProvider();
        await using var rig = await PageRig.CreateAsync(logs: logs);

        rig.Usage.Failure = new InvalidOperationException("Windows would not say");

        var home = await PageRig.GetAsync(await rig.HandOutAsync());

        await Assert.That(home.Status).IsEqualTo(200).Because(home.Raw);
        await Assert.That(home.Body).Contains("<b class=\"m-value\" data-usage=\"cpu\">Measuring</b>");
        await Assert.That(logs.Records.Any(record => record.EventId.Id == 7020)).IsTrue();
        await Assert.That(logs.Logged("What BrowserAI's processes use could not be read for the page, so it shows the last reading.")).IsTrue();
    }

    /// <summary>A reading that came and cannot be worked out is a reading that failed, and the log says so.</summary>
    [Test]
    public async Task AReadingThatCannotBeWorkedOutIsLogged()
    {
        using var logs = new CapturingLoggerProvider();
        await using var rig = await PageRig.CreateAsync(logs: logs);

        // One session twice, which the background never hands over and the next reading cannot compare with.
        var session = new SessionReading("0123456789abcdef", 0, 0, 0, 0);

        rig.Usage.Reading = new UsageReading(new ProcessCounters(0, 0, 0), [], [session, session], 4);

        await Assert.That((await PageRig.GetAsync(await rig.HandOutAsync())).Status).IsEqualTo(200);

        using var stream = await rig.StreamAsync(rig.Gate.Root, 1);

        await Assert.That(await stream.NextNamedAsync(PageEvents.State)).IsNotNull();
        await Assert.That(logs.Records.Any(record => record.EventId.Id == 7020)).IsFalse();

        rig.Clock.Advance(PageService.UsageInterval);

        await Assert.That(logs.Records.Any(record => record.EventId.Id == 7020)).IsTrue();
    }

    /// <summary>Two conversations, one of them working, each with a hidden browser.</summary>
    private static SessionsSnapshot Hidden() =>
        PageBoardTests.Snapshot(
            [
                new HeldSession(PageBoardTests.CheckoutRounding, "reproducing the rounding error in the checkout total", BrowserOpen: true, DrivenBy: "claude-code", DrivenThrough: 301, IdleCloseAt: Now.AddMinutes(7)),
                new HeldSession(@"C:\Code\market-notes\.work\pricing-compare", "comparing the three pricing pages side by side", BrowserOpen: true, DrivenBy: "claude-code", DrivenThrough: 302, IdleCloseAt: Now.AddMinutes(8)),
            ],
            [
                PageBoardTests.Connection(301, "claude-code", @"C:\Code\acme-shop", callRuns: true),
                PageBoardTests.Connection(302, "claude-code", @"C:\Code\market-notes"),
            ]);
}
