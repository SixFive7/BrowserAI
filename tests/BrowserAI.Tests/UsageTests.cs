// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.RegularExpressions;
using BrowserAI.Page;
using BrowserAI.Relay;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// The CPU and memory figures the page draws from the background's readings: what a reading adds up to, what two
/// readings say about the CPU, and one session's lines.
/// </summary>
/// <remarks>Every reading is written here, so each number can be checked by hand.</remarks>
internal sealed partial class UsageTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(2);

    private const long Megabyte = 1024 * 1024;

    private static readonly string[] ChartNames = ["cpu", "own"];

    private static readonly string[] NotMeasuredOnly = ["Not measured"];

    [Test]
    public async Task TheCpuIsWhatEveryProcessAddedBetweenTwoReadingsAsAShareOfTheWholeProcessor()
    {
        var first = PageUsage.Next(
            null,
            Reading(
                background: 1_000_000,
                relays: [new RelayReading(7, 70, new ProcessCounters(500_000, 0, 0))],
                sessions: [new SessionReading("a", 2_000_000, 0, 0, 0)]),
            Start,
            Window);

        // A first reading has nothing to compare with.
        await Assert.That(first.Cpu).IsNull();
        await Assert.That(first.Sessions["a"].Cpu).IsNull();

        // Two seconds later on four processors is 8 s of processor time. The background used 0.2 s, the relay 0.1 s,
        // session a 0.4 s, and session b, which the first reading did not have, 0.08 s since its start: 0.78 s of 8 s.
        var second = PageUsage.Next(
            first,
            Reading(
                background: 3_000_000,
                relays: [new RelayReading(7, 70, new ProcessCounters(1_500_000, 0, 0))],
                sessions: [new SessionReading("a", 6_000_000, 0, 0, 0), new SessionReading("b", 800_000, 0, 0, 0)]),
            Start.AddSeconds(2),
            Window);

        await Assert.That(Rounded(second.Cpu)).IsEqualTo(0.0975);
        await Assert.That(Rounded(second.Sessions["a"].Cpu)).IsEqualTo(0.05);
        await Assert.That(Rounded(second.Sessions["b"].Cpu)).IsEqualTo(0.01);

        // The same pid with another creation time is another relay, here one that started since the last reading, and a
        // session whose time went down is a new job under an old name. Both count from zero and are never negative.
        var third = PageUsage.Next(
            second,
            Reading(
                background: 3_000_000,
                relays: [new RelayReading(7, Start.AddSeconds(3).ToFileTime(), new ProcessCounters(400_000, 0, 0))],
                sessions: [new SessionReading("a", 1_200_000, 0, 0, 0)]),
            Start.AddSeconds(4),
            Window);

        await Assert.That(Rounded(third.Sessions["a"].Cpu)).IsEqualTo(0.015);
        await Assert.That(Rounded(third.Cpu)).IsEqualTo(0.02);

        // A reading that comes more than the window after the last one is a first reading again.
        var late = PageUsage.Next(third, Reading(background: 9_000_000), Start.AddSeconds(4) + Window + TimeSpan.FromSeconds(1), Window);

        await Assert.That(late.Cpu).IsNull();
    }

    /// <summary>
    /// The reading after one that Windows would not give has nothing to compare with. Compared with the zeros of that
    /// one, all the CPU time since the start would be a peak on the chart.
    /// </summary>
    [Test]
    public async Task AReadingAfterOneThatWindowsWouldNotGiveStartsTheComparisonAnew()
    {
        var before = PageUsage.Next(null, Reading(background: 120_000_000), Start, Window);
        var none = PageUsage.Next(before, new UsageReading(new ProcessCounters(0, 0, 0), [], [], 4) { Unreadable = true }, Start.AddSeconds(2), Window);
        var again = PageUsage.Next(none, Reading(background: 120_000_000, own: 46 * Megabyte), Start.AddSeconds(4), Window);
        var after = PageUsage.Next(again, Reading(background: 120_000_000, own: 46 * Megabyte), Start.AddSeconds(6), Window);

        await Assert.That(again.Cpu).IsNull();
        await Assert.That(again.Own.Total).IsEqualTo(46 * Megabyte);
        await Assert.That(after.Cpu).IsEqualTo(0);
    }

    /// <summary>
    /// A relay whose connection broke is in no reading until it has dialled again. Counted from its start at its
    /// return, everything it ever used would be a peak on the chart.
    /// </summary>
    [Test]
    public async Task ARelayThatComesBackAfterAReadingWithoutItIsNoPeak()
    {
        static RelayReading relay(long ticks) => new(7, Start.AddHours(-1).ToFileTime(), new ProcessCounters(ticks, 0, 0));

        var before = PageUsage.Next(null, Reading(relays: [relay(120_000_000)]), Start, Window);
        var without = PageUsage.Next(before, Reading(), Start.AddSeconds(2), Window);
        var back = PageUsage.Next(without, Reading(relays: [relay(120_000_000)]), Start.AddSeconds(4), Window);

        await Assert.That(back.Cpu).IsEqualTo(0);
        await Assert.That(back.History.Select(static point => point.Cpu)).IsEquivalentTo(new double?[] { null, 0, 0 });

        // From then on it is compared again: 0.2 s more in two seconds on four processors.
        await Assert.That(Rounded(PageUsage.Next(back, Reading(relays: [relay(122_000_000)]), Start.AddSeconds(6), Window).Cpu)).IsEqualTo(0.025);
    }

    /// <summary>
    /// A session that was closed and opened again has a new job and its old name. By the next reading the new job can have
    /// used more than the old one had, and all of that was used since.
    /// </summary>
    [Test]
    public async Task ASessionThatWasOpenedAgainCountsFromTheStartOfItsNewJob()
    {
        var (closed, opened) = (new object(), new object());

        static UsageReading reading(long ticks, object job) => Reading(sessions: [new SessionReading("a", ticks, 0, 0, 0) { Job = job }]);

        var before = PageUsage.Next(null, reading(6_000_000, closed), Start, Window);
        var again = PageUsage.Next(before, reading(8_000_000, opened), Start.AddSeconds(20), Window);
        var same = PageUsage.Next(before, reading(8_000_000, closed), Start.AddSeconds(20), Window);

        // Twenty seconds on four processors is 80 s: the new job used 0.8 s of it, and the old one would have used 0.2 s.
        await Assert.That(Rounded(again.Sessions["a"].Cpu)).IsEqualTo(0.01);
        await Assert.That(Rounded(again.Cpu)).IsEqualTo(0.01);
        await Assert.That(Rounded(same.Sessions["a"].Cpu)).IsEqualTo(0.0025);
    }

    /// <summary>
    /// The PC's clock can be set between two readings. The CPU is still a share of the time that passed, the charts keep
    /// their readings and the distance between them, and figures of an hour ago are not taken for those of now.
    /// </summary>
    [Test]
    public async Task AClockThatIsSetBetweenTwoReadingsChangesNoFigure()
    {
        var clock = new ManualClock();
        var source = new FakeUsage();
        var ticks = 0L;

        using var figures = new ShownFigures(source, clock, NullLogger.Instance, static _ => { });

        foreach (var set in new[] { TimeSpan.Zero, TimeSpan.FromSeconds(-1), TimeSpan.FromHours(-1), TimeSpan.FromHours(2) })
        {
            clock.SetTheWallClock(set);
            source.Reading = Reading(sessions: [new SessionReading("a", ticks, 0, 0, 0)]);
            await figures.ReadAsync();

            ticks += TimeSpan.TicksPerSecond;
            clock.Advance(PageService.UsageInterval);
        }

        // One second more in every two, on four processors.
        await Assert.That(Rounded(figures.Last!.Sessions["a"].Cpu)).IsEqualTo(0.125);
        await Assert.That(string.Join(' ', figures.Last.History.Select(point => $"{(figures.Last.At - point.At).TotalSeconds}s={Rounded(point.Cpu) * 1000}"))).IsEqualTo("6s= 4s=125 2s=125 0s=125");

        // An hour in which nothing was read, and the clock is set back by all the time since the last reading.
        clock.Advance(TimeSpan.FromHours(1));
        clock.SetTheWallClock(-(TimeSpan.FromHours(1) + PageService.UsageInterval));

        var reads = source.Reads;

        await figures.ReadForAPageAsync();
        await Assert.That(source.Reads).IsEqualTo(reads + 1);
        await Assert.That(figures.Last.Cpu).IsNull();
    }

    /// <summary>
    /// A reading says what stands for a session it does not have, and the card's sentence, so that an open page does
    /// not keep the figures of the reading before.
    /// </summary>
    [Test]
    public async Task EachReadingSaysWhatStandsForASessionItDoesNotHave()
    {
        var none = PageUsage.Next(null, new UsageReading(new ProcessCounters(0, 0, 0), [], [], 4) { Unreadable = true }, Start, Window);

        foreach (var (usage, words, caption) in new[]
        {
            (none, "Not measured", "Windows on this PC does not say what each process uses, so BrowserAI cannot show it."),
            (PageUsage.Next(none, Reading(), Start.AddSeconds(2), Window), "Not running", "What BrowserAI's own processes use on this PC now."),
        })
        {
            using var data = System.Text.Json.JsonDocument.Parse(UsageContent.EventData(usage, Window));

            await Assert.That(data.RootElement.GetProperty("text").GetProperty("no-session").GetString()).IsEqualTo(words);
            await Assert.That(data.RootElement.GetProperty("caption").GetString()).IsEqualTo(caption);
            await Assert.That(UsageContent.Card(View(usage), Window)).Contains($"<p class=\"caption\" id=\"usage-caption\">{PageContent.Text(caption)}</p>");
        }
    }

    [Test]
    public async Task OwnMemoryIsAddedUpInItsFourPartsAndSharedIsTheLargestAnyOneProcessHolds()
    {
        var usage = PageUsage.Next(
            null,
            new UsageReading(
                new ProcessCounters(0, 46 * Megabyte, 30 * Megabyte),
                [new RelayReading(7, 70, new ProcessCounters(0, 12 * Megabyte, 25 * Megabyte)), new RelayReading(8, 80, new ProcessCounters(0, 13 * Megabyte, 26 * Megabyte))],
                [new SessionReading("a", 0, 400 * Megabyte, 60 * Megabyte, 268 * Megabyte), new SessionReading("b", 0, 512 * Megabyte, 58 * Megabyte, 200 * Megabyte)],
                Processors: 32),
            Start,
            Window);

        await Assert.That(usage.Own).IsEqualTo(new UsageMemory(912 * Megabyte, 118 * Megabyte, 46 * Megabyte, 25 * Megabyte));
        await Assert.That(usage.Own.Total).IsEqualTo(1101 * Megabyte);
        await Assert.That(usage.Shared).IsEqualTo(268 * Megabyte);
        await Assert.That(usage.Sessions["a"].OwnBytes).IsEqualTo(460 * Megabyte);
        await Assert.That(usage.Sessions.ContainsKey("c")).IsFalse();
    }

    /// <summary>
    /// One relay process stands in a reading twice while its lost connection still ends and it has dialled
    /// again. It is counted once, and the readings after it go on.
    /// </summary>
    [Test]
    public async Task ARelayThatStandsInAReadingTwiceIsCountedOnceAndTheReadingsGoOn()
    {
        PageUsage? usage = null;

        for (var second = 0; second <= 4; second += 2)
        {
            var relay = new RelayReading(7, 70, new ProcessCounters(second * 1_000_000L, 12 * Megabyte, 0));

            usage = PageUsage.Next(usage, Reading(relays: [relay, relay]), Start.AddSeconds(second), Window);

            await Assert.That(usage.Own.Connections).IsEqualTo(12 * Megabyte);
        }

        // 0.2 s more in two seconds on four processors.
        await Assert.That(Rounded(usage!.Cpu)).IsEqualTo(0.025);
    }

    /// <summary>
    /// Tabs that come and go at the same moment leave no timer behind: once the last has gone, nothing is
    /// read any more.
    /// </summary>
    [Test]
    public async Task TheReadingsStopWithTheLastTabAlsoWhenTabsComeAndGoTogether()
    {
        var clock = new ManualClock();
        var reads = 0;
        using var watch = new UsageWatch(clock, PageService.UsageInterval, () => reads++);

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            for (var time = 0; time < 5_000; time++)
            {
                watch.TabArrived();
                watch.TabLeft();
            }
        })));

        clock.Advance(PageService.UsageInterval);

        await Assert.That(reads).IsEqualTo(0);

        watch.TabArrived();
        clock.Advance(PageService.UsageInterval);

        await Assert.That(reads).IsEqualTo(1);
    }

    [Test]
    public async Task TheChartsKeepTheReadingsOfTheLastWindowAndNoOlder()
    {
        PageUsage? usage = null;

        for (var second = 0; second <= 180; second += 2)
        {
            usage = PageUsage.Next(usage, Reading(background: second * 10_000L, own: second * Megabyte), Start.AddSeconds(second), Window);
        }

        // At 180 s the window starts just after 60 s: the readings of 62 s to 180 s.
        await Assert.That(usage!.History.Count).IsEqualTo(60);
        await Assert.That(usage.History[0].At).IsEqualTo(Start.AddSeconds(62));
        await Assert.That(usage.History[^1]).IsEqualTo(new UsagePoint(Start.AddSeconds(180), usage.Cpu, 180 * Megabyte));
    }

    [Test]
    public async Task ASessionsLinesSayItsCpuAndOwnMemoryAndPointItsSharedMemoryAtTheOneTotal()
    {
        var session = Session("0123456789abcdef");

        var before = UsageContent.SessionLines(View(null), session, "l-shared-");

        await Assert.That(before).Contains("<dt>CPU</dt><dd data-usage=\"s:0123456789abcdef:cpu\">Measuring</dd>");
        await Assert.That(before).Contains("<dt>Own memory</dt><dd data-usage=\"s:0123456789abcdef:own\">Measuring</dd>");
        await Assert.That(before).Contains("<dt>Shared memory</dt><dd><a id=\"l-shared-0123456789abcdef\" href=\"./?tab=3#card-usage\" data-usage=\"shared-all\">Counted once for all of BrowserAI</a></dd>");

        var first = PageUsage.Next(null, Reading(sessions: [new SessionReading(session.Id, 0, 250 * Megabyte, 62 * Megabyte, 268 * Megabyte)], processors: 8), Start, Window);
        var second = PageUsage.Next(first, Reading(sessions: [new SessionReading(session.Id, 8_000_000, 250 * Megabyte, 62 * Megabyte, 268 * Megabyte)], processors: 8), Start.AddSeconds(2), Window);

        var lines = UsageContent.SessionLines(View(second), session, "l-shared-");

        // 0.8 s of CPU in 2 s on 8 processors is 5 %.
        await Assert.That(lines).Contains("<dd data-usage=\"s:0123456789abcdef:cpu\">5.0%</dd>");
        await Assert.That(lines).Contains("<dd data-usage=\"s:0123456789abcdef:own\">312 MB</dd>");
        await Assert.That(lines).Contains("data-usage=\"shared-all\">About 268 MB for all of BrowserAI</a>");

        // In its first reading a session's memory is known and its CPU is not yet.
        var firstLines = UsageContent.SessionLines(View(first), session, "l-shared-");

        await Assert.That(firstLines).Contains("<dd data-usage=\"s:0123456789abcdef:cpu\">Measuring</dd>");
        await Assert.That(firstLines).Contains("<dd data-usage=\"s:0123456789abcdef:own\">312 MB</dd>");

        // A session that a reading does not have runs nothing, and says so. "Measuring" is only for the time before the
        // first reading.
        var other = UsageContent.SessionLines(View(second), Session("fedcba9876543210"), "l-shared-");

        await Assert.That(other).Contains("<dt>CPU</dt><dd data-usage=\"s:fedcba9876543210:cpu\">Not running</dd>");
        await Assert.That(other).Contains("<dt>Own memory</dt><dd data-usage=\"s:fedcba9876543210:own\">Not running</dd>");
        await Assert.That(other).Contains("<dt>Shared memory</dt><dd><a id=\"l-shared-fedcba9876543210\" href=\"./?tab=3#card-usage\" data-usage=\"shared-all\">About 268 MB for all of BrowserAI</a></dd>");
    }

    [Test]
    public async Task EveryFigureTheLinesCarryIsOneEachReadingSends()
    {
        var session = Session("0123456789abcdef");
        var usage = PageUsage.Next(null, Reading(sessions: [new SessionReading(session.Id, 0, 1, 1, 1)]), Start, Window);
        var keys = UsageKey().Matches(UsageContent.SessionLines(View(usage), session, "l-shared-")).Select(static match => match.Groups[1].Value).ToList();
        var sent = UsageContent.Figures(usage);

        await Assert.That(keys.Count).IsEqualTo(3);

        foreach (var key in keys)
        {
            await Assert.That(sent.ContainsKey(key)).IsTrue().Because($"'{key}' is drawn and no reading sends it");
        }
    }

    [Test]
    public async Task FiguresAreWrittenAsTaskManagerCountsThem()
    {
        await Assert.That(UsageContent.Cpu(null)).IsEqualTo("Measuring");
        await Assert.That(UsageContent.Cpu(0)).IsEqualTo("0.0%");
        await Assert.That(UsageContent.Cpu(0.026)).IsEqualTo("2.6%");
        await Assert.That(UsageContent.Cpu(1)).IsEqualTo("100.0%");
        await Assert.That(UsageContent.Megabytes(0)).IsEqualTo("0 MB");
        await Assert.That(UsageContent.Megabytes(-5)).IsEqualTo("0 MB");
        await Assert.That(UsageContent.Megabytes(1276 * Megabyte)).IsEqualTo("1,276 MB");
        await Assert.That(UsageContent.Megabytes(Megabyte * 3 / 2)).IsEqualTo("2 MB");
    }

    [Test]
    public async Task TheCardSaysEveryFigureWhereEachReadingSendsItAndSaysAboutOfTheSharedMemory()
    {
        var first = PageUsage.Next(null, Card(0), Start, Window);
        var usage = PageUsage.Next(first, Card(8_000_000), Start.AddSeconds(2), Window);
        var card = UsageContent.Card(View(usage), Window);

        // 0.8 s in 2 s on four processors is 10 %. Own memory is the sum of its four parts.
        await Assert.That(card).Contains("<b class=\"m-value\" data-usage=\"cpu\">10.0%</b>");
        await Assert.That(card).Contains("<b class=\"m-value\" data-usage=\"own\">1,101 MB</b>");
        await Assert.That(card).Contains("<dt>Browsers</dt><dd data-usage=\"own-browsers\">912 MB</dd>");
        await Assert.That(card).Contains("<dt>Browser servers</dt><dd data-usage=\"own-servers\">118 MB</dd>");
        await Assert.That(card).Contains("<dt>Background</dt><dd data-usage=\"own-background\">46 MB</dd>");
        await Assert.That(card).Contains("<dt>Connections, one per conversation</dt><dd data-usage=\"own-connections\">25 MB</dd>");
        await Assert.That(card).Contains("<b class=\"m-value\" data-usage=\"shared-about\">about 268 MB</b>");
        await Assert.That(card).Contains("<a class=\"more\" id=\"l-per-session\" href=\"sessions?tab=3\">Per session");
        await Assert.That(card).Contains("data-usage-chart=\"cpu\"");
        await Assert.That(card).Contains("data-usage-chart=\"own\"");

        // Every reading sends each figure the card draws, so none stands still.
        var sent = UsageContent.Figures(usage);

        foreach (var key in UsageKey().Matches(card).Select(static match => match.Groups[1].Value))
        {
            await Assert.That(sent.ContainsKey(key)).IsTrue().Because($"'{key}' is drawn and no reading sends it");
        }

        var charts = UsageContent.Charts(usage, Window);

        await Assert.That(charts.Keys.Order().ToList()).IsEquivalentTo(ChartNames);
        await Assert.That(charts["cpu"]).Contains("aria-label=\"CPU over the last 2 min, now 10.0%\"");
        await Assert.That(charts["own"]).Contains("<span class=\"c-top\">2 GB</span>");
        await Assert.That(card).Contains(charts["cpu"]);

        // The first reading knows the memory and not yet the CPU, so the name of the CPU chart, which a screen reader
        // reads aloud, has no figure in it.
        var firstCharts = UsageContent.Charts(first, Window);

        await Assert.That(firstCharts["cpu"]).Contains("aria-label=\"CPU over the last 2 min\"");
        await Assert.That(firstCharts["own"]).Contains("aria-label=\"Own memory over the last 2 min, now 1,101 MB\"");
    }

    [Test]
    public async Task AReadingWindowsWouldNotGiveSaysNotMeasuredAndNeverZero()
    {
        var usage = PageUsage.Next(null, new UsageReading(new ProcessCounters(0, 0, 0), [], [], 4) { Unreadable = true }, Start, Window);
        var figures = UsageContent.Figures(usage);

        await Assert.That(usage.Unreadable).IsTrue();
        await Assert.That(figures.Values.Distinct().ToList()).IsEquivalentTo(NotMeasuredOnly);
        await Assert.That(UsageContent.Card(View(usage), Window)).Contains("Windows on this PC does not say what each process uses, so BrowserAI cannot show it.");
        await Assert.That(UsageContent.SessionLines(View(usage), Session("0123456789abcdef"), "l-shared-")).Contains("<dd data-usage=\"s:0123456789abcdef:cpu\">Not measured</dd>");
        await Assert.That(usage.History.Count).IsEqualTo(0);
    }

    [Test]
    public async Task EachReadingSendsEveryFigureAndBothCharts()
    {
        var usage = PageUsage.Next(null, Card(0), Start, Window);

        using var data = System.Text.Json.JsonDocument.Parse(UsageContent.EventData(usage, Window));

        var text = data.RootElement.GetProperty("text").EnumerateObject().Select(static member => member.Name).Order().ToList();
        var charts = data.RootElement.GetProperty("charts").EnumerateObject().Select(static member => member.Name).Order().ToList();

        await Assert.That(text).IsEquivalentTo(UsageContent.Figures(usage).Keys.Order().ToList());
        await Assert.That(charts).IsEquivalentTo(ChartNames);
        await Assert.That(data.RootElement.GetProperty("text").GetProperty("own-connections").GetString()).IsEqualTo("25 MB");
    }

    [Test]
    public async Task TheChartsTopsAreTheSmallestStepAboveEveryReading()
    {
        PageUsage? usage = null;

        // 4 % of four processors for two readings, then own memory goes past 1 GB.
        usage = PageUsage.Next(usage, Reading(background: 0, own: 300 * Megabyte), Start, Window);
        usage = PageUsage.Next(usage, Reading(background: 3_200_000, own: 300 * Megabyte), Start.AddSeconds(2), Window);

        await Assert.That(UsageContent.Charts(usage, Window)["cpu"]).Contains("<span class=\"c-top\">5%</span>");
        await Assert.That(UsageContent.Charts(usage, Window)["own"]).Contains("<span class=\"c-top\">512 MB</span>");

        usage = PageUsage.Next(usage, Reading(background: 3_200_000, own: 1_300 * Megabyte), Start.AddSeconds(4), Window);

        await Assert.That(UsageContent.Charts(usage, Window)["own"]).Contains("<span class=\"c-top\">2 GB</span>");

        // Before any reading both charts are empty, and the figures say they are being measured.
        await Assert.That(UsageContent.Charts(null, Window)["cpu"]).DoesNotContain("c-line");
        await Assert.That(UsageContent.Figures(null)["cpu"]).IsEqualTo("Measuring");
    }

    /// <summary>A reading with 46 MB of background, two relays and two sessions.</summary>
    private static UsageReading Card(long background) =>
        new(
            new ProcessCounters(background, 46 * Megabyte, 30 * Megabyte),
            [new RelayReading(7, 70, new ProcessCounters(0, 12 * Megabyte, 25 * Megabyte)), new RelayReading(8, 80, new ProcessCounters(0, 13 * Megabyte, 26 * Megabyte))],
            [new SessionReading("a", 0, 400 * Megabyte, 60 * Megabyte, 268 * Megabyte), new SessionReading("b", 0, 512 * Megabyte, 58 * Megabyte, 200 * Megabyte)],
            4);

    /// <summary>A share in six decimals, which is as far as the numbers above are worked out by hand.</summary>
    private static double? Rounded(double? share) => share is { } known ? Math.Round(known, 6) : null;

    private static UsageReading Reading(
        long background = 0,
        long own = 0,
        IReadOnlyList<RelayReading>? relays = null,
        IReadOnlyList<SessionReading>? sessions = null,
        int processors = 4) =>
        new(new ProcessCounters(background, own, 0), relays ?? [], sessions ?? [], processors);

    private static SessionEntry Session(string id) => new(id, @"C:\work\session", "Testing", BrowserOpen: true, []);

    private static PageView View(PageUsage? usage) =>
        new(
            new PageFacts
            {
                Version = "9.0.0",
                InstallRoot = @"C:\install",
                DataRoot = @"C:\data",
                LogDirectory = @"C:\data\logs",
                ServerCommand = null,
                ServerRefusal = null,
                RelayHold = RelayConstants.IdleCountdown,
            },
            SessionsSnapshot.Empty,
            null)
        {
            Tab = 3,
            Usage = usage,
        };

    [GeneratedRegex("data-usage=\"([^\"]+)\"")]
    private static partial Regex UsageKey();
}
