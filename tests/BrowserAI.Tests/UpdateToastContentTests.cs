// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.RegularExpressions;
using System.Xml.Linq;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// The four update notifications as Windows gets them, and the live countdown of the one that says an update is
/// ready.
/// </summary>
/// <remarks>
/// Every one is a reminder, which Windows keeps on the screen until the user acts, and has a button that activates
/// in the background, which Microsoft asks of a reminder. Only the four fields of the progress element are bound,
/// because those were seen to update in place without a new banner or a sound; bound text was never tried. No
/// notification is shown here: the XML, the bound values and the arguments of each click are checked.
/// </remarks>
internal sealed partial class UpdateToastContentTests
{
    /// <summary>A moment on the hour, so that the time of the install is easy to read.</summary>
    private static readonly DateTimeOffset T0 = new(2026, 10, 8, 12, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// The ready notification names the version and the reconnects the update will cost, binds its countdown, and has
    /// the buttons Install now and Wait for inactivity.
    /// </summary>
    [Test]
    public async Task TheReadyToastIsAReminderWithInstallNowAndWaitForInactivity()
    {
        var toast = Load(UpdateToastContent.Ready("1.2.0", Holds()));

        await AssertReminder(toast);
        await Assert.That(Joined(Texts(toast))).IsEqualTo(Joined(
        [
            "BrowserAI 1.2.0 is ready to install",
            "It installs by itself once BrowserAI has been idle.",
            "After the update: run /mcp, BrowserAI, Reconnect in 1 Claude Code terminal; 1 Codex conversation needs a new one.",
        ]));

        var progress = toast.Descendants("progress").Single();

        await Assert.That((string?)progress.Attribute("title")).IsEqualTo("{progressTitle}");
        await Assert.That((string?)progress.Attribute("value")).IsEqualTo("{progressValue}");
        await Assert.That((string?)progress.Attribute("valueStringOverride")).IsEqualTo("{progressValueString}");
        await Assert.That((string?)progress.Attribute("status")).IsEqualTo("{progressStatus}");

        await Assert.That(Joined(Buttons(toast))).IsEqualTo(Joined(["Install now", "Wait for inactivity"]));
        await Assert.That(Joined(Clicks(toast))).IsEqualTo(Joined(
            [new ToastClick(ToastAction.UpdatePage, "1.2.0"), new ToastClick(ToastAction.Wait, "1.2.0")]));

        // A click on the notification itself does what Install now does.
        await Assert.That(UpdateToastContent.Parse((string?)toast.Root!.Attribute("launch"))).IsEqualTo(new ToastClick(ToastAction.UpdatePage, "1.2.0"));

        // Without a conversation that needs a reconnect it says nothing about reconnects, because an app that connects
        // later could make that untrue.
        var quiet = Load(UpdateToastContent.Ready("1.2.0", new UpdateHoldSnapshot(T0, UpdateHoldState.Held, "1.2.0", [], [], [])));

        await Assert.That(Joined(Texts(quiet))).IsEqualTo(Joined(["BrowserAI 1.2.0 is ready to install", "It installs by itself once BrowserAI has been idle."]));
    }

    /// <summary>
    /// The ready notification binds exactly the values its data has. Windows would show the placeholder of a field
    /// without a value.
    /// </summary>
    [Test]
    public async Task EveryFieldTheReadyToastBindsIsAProgressFieldItsDataSupplies()
    {
        var xml = UpdateToastContent.Ready("1.2.0", Holds());
        var bound = Placeholder().Matches(xml).Select(match => match.Groups[1].Value).Order(StringComparer.Ordinal).ToList();
        var (values, _) = UpdateToastContent.ReadyData(Holds(), T0, TimeZoneInfo.Utc, default);

        await Assert.That(Joined(bound)).IsEqualTo("progressStatus | progressTitle | progressValue | progressValueString");
        await Assert.That(Joined(values.Keys.Order(StringComparer.Ordinal))).IsEqualTo(Joined(bound));

        // No line of text is bound.
        await Assert.That(Texts(Load(xml)).Any(text => text.Contains('{', StringComparison.Ordinal))).IsFalse();
    }

    /// <summary>
    /// The installing, installed and failed notifications are reminders too, each with its own text and buttons.
    /// </summary>
    [Test]
    public async Task TheInstallingInstalledAndFailedToastsSayWhatHappenedAndOfferWhatTDecided()
    {
        var installing = Load(UpdateToastContent.Installing("1.2.0"));

        await AssertReminder(installing);
        await Assert.That(Joined(Texts(installing))).IsEqualTo(Joined(["Installing BrowserAI 1.2.0 now", "A notification says when it is done."]));
        await Assert.That(Joined(Buttons(installing))).IsEqualTo(Joined(["Dismiss"]));
        await Assert.That(Joined(Clicks(installing))).IsEqualTo(Joined([new ToastClick(ToastAction.Dismiss, null)]));

        var installed = Load(UpdateToastContent.Installed("1.2.0"));

        await AssertReminder(installed);
        await Assert.That(Joined(Texts(installed))).IsEqualTo(Joined(["BrowserAI 1.2.0 is installed"]));
        await Assert.That(Joined(Buttons(installed))).IsEqualTo(Joined(["Changelog", "Dismiss"]));
        await Assert.That(Joined(Clicks(installed))).IsEqualTo(Joined([new ToastClick(ToastAction.Changelog, "1.2.0"), new ToastClick(ToastAction.Dismiss, null)]));
        await Assert.That(UpdateToastContent.Parse((string?)installed.Root!.Attribute("launch"))).IsEqualTo(new ToastClick(ToastAction.Changelog, "1.2.0"));

        var velopack = @"%LocalAppData%\velopack\velopack_BrowserAI.app.log";
        var own = @"C:\Users\someone\AppData\Local\BrowserAI\logs";
        var failed = Load(UpdateToastContent.Failed("1.2.0", "1.1.0", velopack, own));

        await AssertReminder(failed);
        await Assert.That(Joined(Texts(failed))).IsEqualTo(Joined(
        [
            "The update to 1.2.0 failed",
            "BrowserAI 1.1.0 is still installed.",
            $@"Velopack's log is in %LocalAppData%\velopack, and BrowserAI's in {own}.",
        ]));
        await Assert.That(Joined(Buttons(failed))).IsEqualTo(Joined(["Dismiss"]));
        await Assert.That(Joined(Clicks(failed))).IsEqualTo(Joined([new ToastClick(ToastAction.Dismiss, null)]));
    }

    /// <summary>
    /// A version or a path is written into the XML as text: markup in it changes nothing, and a click gives it back
    /// exactly.
    /// </summary>
    [Test]
    public async Task WhatAToastIsGivenIsWrittenAsTextAndReadBackExactly()
    {
        const string Odd = "1.2.0-a&b<c>\"d'e f=g%h";

        var ready = Load(UpdateToastContent.Ready(Odd, Holds()));

        await Assert.That(Texts(ready)[0]).IsEqualTo($"BrowserAI {Odd} is ready to install");
        await Assert.That(Clicks(ready)[0]).IsEqualTo(new ToastClick(ToastAction.UpdatePage, Odd));
        await Assert.That(ready.Descendants("action").Count()).IsEqualTo(2);
        await Assert.That(UpdateToastContent.Parse(UpdateToastContent.Arguments(ToastAction.Changelog, Odd))).IsEqualTo(new ToastClick(ToastAction.Changelog, Odd));

        var failed = Load(UpdateToastContent.Failed(Odd, Odd, "<a>", "&b"));

        await Assert.That(Texts(failed)[2]).IsEqualTo("Velopack's log is in <a>, and BrowserAI's in &b.");
    }

    /// <summary>
    /// The countdown is the longest one still running among everything that keeps the update waiting, which is counted
    /// by kind.
    /// </summary>
    /// <remarks>
    /// A conversation whose countdown has run out no longer counts as an agent. It still needs its reconnect, because
    /// every relay ends when the update installs.
    /// </remarks>
    [Test]
    public async Task TheCountdownIsTheLongestStillRunningAndTheHoldersAreCountedByKind()
    {
        var holds = Holds();

        await Assert.That(holds.WaitAt(T0)).IsEqualTo(new UpdateWaitReading(UpdateWait.Counting, T0.AddMinutes(50)));
        await Assert.That(Joined(holds.HoldingRelaysAt(T0).Select(relay => relay.Client))).IsEqualTo("Claude Code 2.1.290 | Claude Code 2.1.290 (VS Code)");

        var (first, track) = UpdateToastContent.ReadyData(holds, T0, TimeZoneInfo.Utc, default);

        await Assert.That(first["progressTitle"]).IsEqualTo("2 agents, 1 hidden browser, 1 window");
        await Assert.That(first["progressStatus"]).IsEqualTo("Installs in 50:00 if nothing uses it");
        await Assert.That(first["progressValueString"]).IsEqualTo("at 12:50");
        await Assert.That(first["progressValue"]).IsEqualTo("0.0000");
        await Assert.That(track).IsEqualTo(new CountdownTrack(T0.AddMinutes(50), TimeSpan.FromMinutes(50)));

        var (later, _) = UpdateToastContent.ReadyData(holds, T0.AddSeconds(10), TimeZoneInfo.Utc, track);

        await Assert.That(later["progressStatus"]).IsEqualTo("Installs in 49:50 if nothing uses it");
        await Assert.That(later["progressValue"]).IsEqualTo("0.0033");

        // At 8 minutes the terminal's countdown runs out and it no longer counts. The hidden browser's ran out at 5, and
        // it counts for as long as it is listed, which is while it closes.
        var (eightMinutes, _) = UpdateToastContent.ReadyData(holds, T0.AddMinutes(8), TimeZoneInfo.Utc, track);

        await Assert.That(eightMinutes["progressTitle"]).IsEqualTo("1 hidden browser, 1 window");
        await Assert.That(eightMinutes["progressStatus"]).IsEqualTo("Installs in 42:00 if nothing uses it");
    }

    /// <summary>When use moves the longest countdown later, the bar starts again from empty.</summary>
    [Test]
    public async Task ActivityThatMovesTheCountdownLaterStartsTheBarAgain()
    {
        var (_, track) = UpdateToastContent.ReadyData(Holds(), T0, TimeZoneInfo.Utc, default);

        // The window was used after ten minutes: an hour from then.
        var moved = Holds() with { VisibleWindows = [new HoldingSession(@"C:\work\window", "A form the person fills in", T0.AddMinutes(70))] };
        var (values, next) = UpdateToastContent.ReadyData(moved, T0.AddMinutes(10), TimeZoneInfo.Utc, track);

        await Assert.That(values["progressValue"]).IsEqualTo("0.0000");
        await Assert.That(values["progressStatus"]).IsEqualTo("Installs in 1:00:00 if nothing uses it");
        await Assert.That(values["progressValueString"]).IsEqualTo("at 13:10");
        await Assert.That(next).IsEqualTo(new CountdownTrack(T0.AddMinutes(70), TimeSpan.FromMinutes(60)));

        // A countdown that gets shorter keeps the bar's length, so the bar only jumps forward.
        var shorter = Holds() with { VisibleWindows = [new HoldingSession(@"C:\work\window", null, T0.AddMinutes(40))] };
        var (sooner, kept) = UpdateToastContent.ReadyData(shorter, T0.AddMinutes(20), TimeZoneInfo.Utc, next);

        await Assert.That(kept).IsEqualTo(new CountdownTrack(T0.AddMinutes(40), TimeSpan.FromMinutes(60)));
        await Assert.That(sooner["progressValue"]).IsEqualTo("0.6667");

        // The time of the install is in the time zone it is given.
        var plusTwo = TimeZoneInfo.CreateCustomTimeZone("plus-two", TimeSpan.FromHours(2), "plus-two", "plus-two");
        var (zoned, _) = UpdateToastContent.ReadyData(moved, T0.AddMinutes(10), plusTwo, next);

        await Assert.That(zoned["progressValueString"]).IsEqualTo("at 15:10");
    }

    /// <summary>
    /// While another program is in the way of the update, the countdown runs to the moment BrowserAI looks again, and
    /// says so on one line.
    /// </summary>
    [Test]
    public async Task AProgramInTheWayCountsDownToTheNextLook()
    {
        var blocked = new UpdateHoldSnapshot(T0, UpdateHoldState.Held, "1.2.0", [], [], []) { InTheWay = new UpdateObstacle(new ProgramInTheWay("cmd.exe", @"C:\app\current"), T0.AddMinutes(10)) };
        var (values, track) = UpdateToastContent.ReadyData(blocked, T0, TimeZoneInfo.Utc, default);

        await Assert.That(blocked.WaitAt(T0)).IsEqualTo(new UpdateWaitReading(UpdateWait.ProgramInTheWay, T0.AddMinutes(10)));
        await Assert.That(values["progressTitle"]).IsEqualTo("Nothing uses BrowserAI now");
        await Assert.That(values["progressStatus"]).IsEqualTo("Looks again in 10:00: a program is in the way");
        await Assert.That(BannerText.Width(values["progressStatus"])).IsLessThanOrEqualTo(BannerText.LinePixels);
        await Assert.That(values["progressValueString"]).IsEqualTo("at " + T0.AddMinutes(10).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture));
        await Assert.That(track).IsEqualTo(new CountdownTrack(T0.AddMinutes(10), TimeSpan.FromMinutes(10)));

        foreach (var (obstacle, said) in ((UpdateObstacle, string)[])
            [
                (new UpdateObstacle(null, T0.AddMinutes(10), @"C:\app\current\work"), "Looks again in 10:00: a session is in the way"),
                (new UpdateObstacle(null, T0.AddMinutes(10)), "Looks again in 10:00: the look did not finish"),
            ])
        {
            var (other, _) = UpdateToastContent.ReadyData(blocked with { InTheWay = obstacle }, T0, TimeZoneInfo.Utc, default);

            await Assert.That(other["progressStatus"]).IsEqualTo(said);
            await Assert.That(BannerText.Width(said)).IsLessThanOrEqualTo(BannerText.LinePixels);
        }
    }

    /// <summary>Without a countdown the notification says what the update waits for.</summary>
    [Test]
    public async Task AHolderWithNoCountdownSaysWhatTheWaitIsFor()
    {
        var empty = new UpdateHoldSnapshot(T0, UpdateHoldState.Held, "1.2.0", [], [], []);

        var window = empty with { VisibleWindows = [new HoldingSession(@"C:\w", null, null)], HiddenSessions = [new HoldingSession(@"C:\h", null, null)] };
        await AssertWait(window, UpdateWait.WindowNeverCloses, "Waits for you to close the window", "no countdown", "0.0000");

        var session = empty with { HiddenSessions = [new HoldingSession(@"C:\h", null, null), new HoldingSession(@"C:\i", null, T0.AddMinutes(3))] };
        await AssertWait(session, UpdateWait.SessionNeverCloses, "Waits for an agent to close its session", "no countdown", "0.0000");

        // A session without an open browser is no window and no hidden browser.
        var closed = empty with { SessionsWithNoBrowser = [new HoldingSession(@"C:\w", null, null)] };
        await AssertWait(closed, UpdateWait.SessionWithNoBrowserNeverCloses, "Waits for an agent to close its session", "no countdown", "0.0000");
        await Assert.That(UpdateToastContent.ReadyData(closed, T0, TimeZoneInfo.Utc, default).Values["progressTitle"]).IsEqualTo("1 session with no browser open");

        var call = empty with { Relays = [new HoldingRelay("Codex 0.161.0", @"C:\p", T0.AddMinutes(-2), CallInFlight: true, RelayReconnect.NewConversation)] };
        await AssertWait(call, UpdateWait.CallRunning, "Waits for a running call to finish", "no countdown", "1.0000");
        await Assert.That(UpdateToastContent.ReadyData(call, T0, TimeZoneInfo.Utc, default).Values["progressTitle"]).IsEqualTo("1 agent");

        var closing = empty with { HiddenSessions = [new HoldingSession(@"C:\h", null, T0.AddSeconds(-5))] };
        await AssertWait(closing, UpdateWait.Closing, "Installs once the last browser has closed", "soon", "1.0000");

        var idle = empty with { Relays = [new HoldingRelay("Claude Code 2.1.290", null, T0.AddMinutes(-1), CallInFlight: false, RelayReconnect.None)] };
        await AssertWait(idle, UpdateWait.NothingHolds, "Installs once every app confirms it", "no countdown", "1.0000");
        await Assert.That(UpdateToastContent.ReadyData(idle, T0, TimeZoneInfo.Utc, default).Values["progressTitle"]).IsEqualTo("Nothing uses BrowserAI now");
        await Assert.That(UpdateToastContent.Reconnects(idle)).IsNull();
    }

    /// <summary>
    /// Several of a kind are in the plural, every reconnect is counted whether that conversation keeps the update
    /// waiting or not, and an app nobody knows may need one.
    /// </summary>
    [Test]
    public async Task SeveralOfAKindAreCountedAndAnUnknownClientIsNamed()
    {
        var holds = new UpdateHoldSnapshot(
            T0,
            UpdateHoldState.Held,
            "1.2.0",
            [new HoldingSession(@"C:\a", null, T0.AddMinutes(1)), new HoldingSession(@"C:\b", null, T0.AddMinutes(2))],
            [new HoldingSession(@"C:\c", null, T0.AddMinutes(3)), new HoldingSession(@"C:\d", null, T0.AddMinutes(4))],
            [
                new HoldingRelay("Claude Code", null, T0.AddMinutes(5), CallInFlight: false, RelayReconnect.McpReconnect),
                new HoldingRelay("Claude Code", null, T0.AddMinutes(-5), CallInFlight: false, RelayReconnect.McpReconnect),
                new HoldingRelay("Codex", null, T0.AddMinutes(5), CallInFlight: false, RelayReconnect.NewConversation),
                new HoldingRelay("Codex", null, T0.AddMinutes(5), CallInFlight: false, RelayReconnect.NewConversation),
                new HoldingRelay("someclient", null, T0.AddMinutes(5), CallInFlight: false, RelayReconnect.Unknown),
                new HoldingRelay("Claude Code (VS Code)", null, T0.AddMinutes(5), CallInFlight: false, RelayReconnect.None),
            ]);

        var (values, _) = UpdateToastContent.ReadyData(holds, T0, TimeZoneInfo.Utc, default);

        await Assert.That(values["progressTitle"]).IsEqualTo("5 agents, 2 hidden browsers, 2 windows");
        await Assert.That(UpdateToastContent.Reconnects(holds)).IsEqualTo(
            "After the update: run /mcp, BrowserAI, Reconnect in 2 Claude Code terminals; 2 Codex conversations need a new one; 1 client may need a reconnect.");
    }

    /// <summary>
    /// A conversation that needs a reconnect is named as its VS Code tab shows it, two of a kind at most, and the rest
    /// are counted.
    /// </summary>
    /// <remarks>
    /// A tab of the Claude Code extension (2.1.292) shows at most 25 characters of a title. The command comes first in
    /// the line, and a form that would break a title over two lines is not used.
    /// </remarks>
    [Test]
    public async Task EachReconnectNamesItsConversationAsItsTabShowsIt()
    {
        static HoldingRelay relay(RelayReconnect reconnect, ConversationName? name) =>
            new("Claude Code 2.1.296", @"C:\Source\BrowserAI", T0.AddMinutes(5), CallInFlight: false, reconnect, Label: name);

        var holds = new UpdateHoldSnapshot(T0, UpdateHoldState.Held, "1.2.0", [], [],
        [
            relay(RelayReconnect.McpReconnect, new ConversationName("Fix the login bug", IsTitle: true)),
            relay(RelayReconnect.McpReconnect, new ConversationName("Refactor the session index for speed", IsTitle: true)),
            relay(RelayReconnect.McpReconnect, new ConversationName("Claude Code in BrowserAI", IsTitle: false)),
            relay(RelayReconnect.McpReconnect, null),
            relay(RelayReconnect.NewConversation, new ConversationName("Codex in BrowserAI", IsTitle: false)),
            relay(RelayReconnect.Unknown, null),
            relay(RelayReconnect.None, new ConversationName("A tab that comes back by itself", IsTitle: true)),
        ]);

        var terminals = holds with { Relays = [.. holds.Relays.Where(relay => relay.Reconnect is RelayReconnect.McpReconnect)] };

        // The second title would be broken over two lines here, so one is named and the rest are counted.
        await Assert.That(UpdateToastContent.Reconnects(terminals)).IsEqualTo(
            "After the update: run /mcp, BrowserAI, Reconnect in \"Fix the login bug\" and 3 more.");

        // Two titles that fit are both named.
        var two = holds with
        {
            Relays =
            [
                relay(RelayReconnect.McpReconnect, new ConversationName("Fix the login bug", IsTitle: true)),
                relay(RelayReconnect.McpReconnect, new ConversationName("Write the docs", IsTitle: true)),
            ],
        };

        await Assert.That(UpdateToastContent.Reconnects(two)).IsEqualTo(
            "After the update: run /mcp, BrowserAI, Reconnect in \"Fix the login bug\" and \"Write the docs\".");

        // A named Codex conversation needs a new conversation; a counted one needs a new one.
        var codex = holds with { Relays = [.. holds.Relays.Where(relay => relay.Reconnect is RelayReconnect.NewConversation)] };

        await Assert.That(UpdateToastContent.Reconnects(codex)).IsEqualTo("After the update: Codex in BrowserAI needs a new conversation.");

        // All three kinds at once are too many names for the banner.
        await Assert.That(UpdateToastContent.Reconnects(holds)).IsEqualTo(
            "After the update: run /mcp, BrowserAI, Reconnect in 4 Claude Code terminals; 1 Codex conversation needs a new one; 1 client may need a reconnect.");

        // One of a kind, by its name.
        var one = holds with { Relays = [relay(RelayReconnect.McpReconnect, new ConversationName("Fix the login bug", IsTitle: true))] };

        await Assert.That(UpdateToastContent.Reconnects(one)).IsEqualTo("After the update: run /mcp, BrowserAI, Reconnect in \"Fix the login bug\".");

        // It is the third line of the ready notification.
        await Assert.That(Texts(Load(UpdateToastContent.Ready("1.2.0", one)))[2]).IsEqualTo("After the update: run /mcp, BrowserAI, Reconnect in \"Fix the login bug\".");

        // A cut never leaves half a surrogate pair.
        await Assert.That(ConversationName.Cut(new string('a', 23) + "\U0001F600" + "bbb")).IsEqualTo(new string('a', 23) + "...");
        await Assert.That(ConversationName.Cut("Exactly twenty-five chars")).IsEqualTo("Exactly twenty-five chars");
    }

    /// <summary>
    /// The line that counts what keeps the update waiting fits the banner, with up to 99 of each of the four kinds.
    /// </summary>
    /// <remarks>
    /// The line below was cut off on a real screen, whose banner is 362 pixels wide, so it has to be over the limit.
    /// Sessions without an open browser are written in full only where that fits.
    /// </remarks>
    [Test]
    public async Task TheHoldersLineFitsTheBannerAtTheLongestRealisticCounts()
    {
        const string Measured = "In use by 3 agents, 2 hidden browsers and 1 visible window";

        await Assert.That(Measured.Length).IsGreaterThan(UpdateToastContent.HoldersLineCharacters);

        int[] counts = [0, 1, 9, 99];
        var lines = new List<string>();

        foreach (var agents in counts)
        {
            foreach (var hidden in counts)
            {
                foreach (var visible in counts)
                {
                    foreach (var closed in counts)
                    {
                        var (values, _) = UpdateToastContent.ReadyData(Counted(agents, hidden, visible, closed), T0, TimeZoneInfo.Utc, default);

                        lines.Add(values[UpdateToastContent.HoldersField]);
                    }
                }
            }
        }

        var longest = lines.MaxBy(line => line.Length)!;

        await Assert.That(lines.Count).IsEqualTo(256);
        await Assert.That(longest.Length)
            .IsLessThanOrEqualTo(UpdateToastContent.HoldersLineCharacters)
            .Because($"'{longest}' is {longest.Length} characters, and the banner showed {UpdateToastContent.HoldersLineCharacters} of the measured line whole");
    }

    /// <summary>
    /// The text of every notification fits its banner whole: two lines for a title and four for the rest together.
    /// </summary>
    /// <remarks>
    /// The width is measured in pixels by <see cref="BannerText"/>, because a count of characters does not tell: a line
    /// of 53 characters did not fit where one of 54 did.
    /// </remarks>
    [Test]
    public async Task EveryToastsTextShowsWholeInItsBanner()
    {
        // First the measure itself, against what a real banner showed.
        foreach (var line in BannerText.ShownWhole)
        {
            await Assert.That(BannerText.Width(line)).IsLessThanOrEqualTo(BannerText.LinePixels).Because($"the banner showed '{line}' whole");
        }

        foreach (var text in BannerText.DidNotFit)
        {
            await Assert.That(BannerText.Width(text)).IsGreaterThan(BannerText.LinePixels).Because($"the banner did not fit '{text}' on one line");
        }

        foreach (var (text, lines) in BannerText.Wrapped)
        {
            await Assert.That(BannerText.Lines(text).Count).IsGreaterThanOrEqualTo(lines).Because($"the banner took {lines} lines for '{text}'");
        }

        // The reconnect line gets what the second line leaves of the four.
        await Assert.That(BannerText.DescriptionLines - BannerText.Lines(UpdateToastContent.InstallsWhenIdle).Count).IsEqualTo(UpdateToastContent.ReconnectLines);

        var toasts = EveryToast("1.10.10", "1.10.9");
        var over = new List<string>();
        var named = 0;

        foreach (var (what, xml) in toasts)
        {
            var texts = Texts(Load(xml));
            var title = BannerText.Lines(texts[0]).Count;
            var description = texts.Skip(1).Sum(text => BannerText.Lines(text).Count);

            if (what.StartsWith("ready", StringComparison.Ordinal) && texts.Count > 2
                && (texts[2].Contains('"', StringComparison.Ordinal) || texts[2].Contains(" in ", StringComparison.Ordinal)))
            {
                named++;
            }

            if (title > BannerText.TitleLines || description > BannerText.DescriptionLines)
            {
                over.Add($"{what}: the title takes {title} lines and the rest {description}: {string.Join(" / ", texts.Skip(1))}");
            }
        }

        // Every ready notification, four others, and the installed one at every count.
        var counted = States.Count(state => !state.Named);

        await Assert.That(toasts.Count).IsEqualTo((States.Length * States.Length * States.Length) + 4 + (counted * counted * counted));
        await Assert.That(named).IsGreaterThan(0).Because("a line with room for names spells them out");
        await Assert.That(string.Join(Environment.NewLine, over)).IsEmpty();
    }

    /// <summary>
    /// No notification breaks a command, a version or a quoted name over two lines, with versions that have a
    /// pre-release label as well.
    /// </summary>
    /// <remarks>
    /// The banner breaks a line after a slash or a hyphen that a letter follows, and not only at a space.
    /// <see cref="BannerText"/> does the same.
    /// </remarks>
    [Test]
    public async Task NoCommandVersionOrQuotedNameIsSplitAcrossTwoLines()
    {
        // First the measure itself: the lines a real banner made of these texts.
        foreach (var (text, lines) in BannerText.WrappedExactly)
        {
            await Assert.That(Joined(BannerText.Lines(text))).IsEqualTo(Joined(lines)).Because($"the banner gave '{text}' these lines");
        }

        // Three breaks that a real banner made, which the check below has to see.
        await Assert.That(Joined(BannerText.SplitInside(BannerText.WrappedExactly[0].Text, ["/mcp"]))).IsEqualTo("/mcp");
        await Assert.That(Joined(BannerText.SplitInside(BannerText.WrappedExactly[1].Text, ["\"Summarise the open issues\""]))).IsEqualTo("\"Summarise the open issues\"");
        await Assert.That(Joined(BannerText.SplitInside(BannerText.WrappedExactly[2].Text, ["1.1.1-alpha.0.323", "1.1.1-alpha.0.325"]))).IsEqualTo("1.1.1-alpha.0.325");

        var split = new List<string>();
        var looked = 0;

        foreach (var (version, earlier) in new[] { ("1.1.1-alpha.0.323", "1.1.1-alpha.0.322"), ("10.10.10-alpha.10.1000", "10.10.10-alpha.10.999") })
        {
            foreach (var (what, xml) in EveryToast(version, earlier))
            {
                foreach (var text in Texts(Load(xml)))
                {
                    string[] pieces = [.. Commands, version, earlier, .. QuotedName().Matches(text).Select(match => match.Value)];

                    looked++;
                    split.AddRange(BannerText.SplitInside(text, pieces).Select(piece => $"{what}, {version}: {piece} is split in: {text}"));
                }
            }
        }

        await Assert.That(looked).IsGreaterThan(2 * States.Length * States.Length * States.Length);
        await Assert.That(string.Join(Environment.NewLine, split)).IsEmpty();
    }

    /// <summary>What is left is in whole seconds, rounded up, and gets hours from one hour on.</summary>
    [Test]
    public async Task WhatIsLeftIsWholeSecondsRoundedUp()
    {
        await Assert.That(UpdateToastContent.Remaining(TimeSpan.Zero)).IsEqualTo("0:00");
        await Assert.That(UpdateToastContent.Remaining(TimeSpan.FromSeconds(-3))).IsEqualTo("0:00");
        await Assert.That(UpdateToastContent.Remaining(TimeSpan.FromMilliseconds(9_400))).IsEqualTo("0:10");
        await Assert.That(UpdateToastContent.Remaining(TimeSpan.FromMilliseconds(570_400))).IsEqualTo("9:31");
        await Assert.That(UpdateToastContent.Remaining(TimeSpan.FromMinutes(50))).IsEqualTo("50:00");
        await Assert.That(UpdateToastContent.Remaining(TimeSpan.FromHours(1))).IsEqualTo("1:00:00");
        await Assert.That(UpdateToastContent.Remaining(new TimeSpan(1, 2, 3))).IsEqualTo("1:02:03");
    }

    [Test]
    public async Task AClickIsReadBackFromItsArgumentsAndAnythingElseIsNothing()
    {
        await Assert.That(UpdateToastContent.Parse("action=update-page&version=1.2.0")).IsEqualTo(new ToastClick(ToastAction.UpdatePage, "1.2.0"));
        await Assert.That(UpdateToastContent.Parse("action=install-now&version=1.2.0")).IsEqualTo(new ToastClick(ToastAction.UpdatePage, "1.2.0"));
        await Assert.That(UpdateToastContent.Parse("action=wait&version=1.2.0")).IsEqualTo(new ToastClick(ToastAction.Wait, "1.2.0"));
        await Assert.That(UpdateToastContent.Parse("action=changelog&version=1.2.0")).IsEqualTo(new ToastClick(ToastAction.Changelog, "1.2.0"));
        await Assert.That(UpdateToastContent.Parse("action=dismiss")).IsEqualTo(new ToastClick(ToastAction.Dismiss, null));
        await Assert.That(UpdateToastContent.Parse("version=1.2.0&action=wait")).IsEqualTo(new ToastClick(ToastAction.Wait, "1.2.0"));

        await Assert.That(UpdateToastContent.Parse("action=review")).IsEqualTo(new ToastClick(ToastAction.None, null));
        await Assert.That(UpdateToastContent.Parse("action=review&version=1.2.0")).IsEqualTo(new ToastClick(ToastAction.None, null));
        await Assert.That(UpdateToastContent.Parse("nonsense")).IsEqualTo(new ToastClick(ToastAction.None, null));
        await Assert.That(UpdateToastContent.Parse(string.Empty)).IsEqualTo(new ToastClick(ToastAction.None, null));
        await Assert.That(UpdateToastContent.Parse(null)).IsEqualTo(new ToastClick(ToastAction.None, null));
    }

    /// <summary>Every notification is a reminder, and has only buttons that BrowserAI reads back.</summary>
    private static async Task AssertReminder(XDocument toast)
    {
        await Assert.That(toast.Root!.Name.LocalName).IsEqualTo("toast");
        await Assert.That((string?)toast.Root.Attribute("scenario")).IsEqualTo("reminder");
        await Assert.That((string?)toast.Descendants("binding").Single().Attribute("template")).IsEqualTo("ToastGeneric");

        var actions = toast.Descendants("action").ToList();

        await Assert.That(actions).IsNotEmpty();

        foreach (var action in actions)
        {
            await Assert.That((string?)action.Attribute("activationType")).IsEqualTo("background");
            await Assert.That(UpdateToastContent.Parse((string?)action.Attribute("arguments")).Action).IsNotEqualTo(ToastAction.None);
        }

        await Assert.That(UpdateToastContent.Parse((string?)toast.Root.Attribute("launch")).Action).IsNotEqualTo(ToastAction.None);
    }

    /// <summary>What the notification says of a wait that has no countdown.</summary>
    private static async Task AssertWait(UpdateHoldSnapshot holds, UpdateWait wait, string status, string valueString, string value)
    {
        await Assert.That(holds.WaitAt(T0)).IsEqualTo(new UpdateWaitReading(wait, null));

        var (values, _) = UpdateToastContent.ReadyData(holds, T0, TimeZoneInfo.Utc, default);

        await Assert.That(values["progressStatus"]).IsEqualTo(status);
        await Assert.That(values["progressValueString"]).IsEqualTo(valueString);
        await Assert.That(values["progressValue"]).IsEqualTo(value);
    }

    /// <summary>
    /// A waiting update: a hidden browser that closes in five minutes, a visible window in fifty, a conversation in a
    /// terminal in eight, one of VS Code in three, and one of Codex whose countdown has run out.
    /// </summary>
    private static UpdateHoldSnapshot Holds() => new(
        T0,
        UpdateHoldState.Held,
        "1.2.0",
        [new HoldingSession(@"C:\work\hidden", "Reads the release notes", T0.AddMinutes(5))],
        [new HoldingSession(@"C:\work\window", "A form the person fills in", T0.AddMinutes(50))],
        [
            new HoldingRelay("Claude Code 2.1.290", @"C:\Source\one", T0.AddMinutes(8), CallInFlight: false, RelayReconnect.McpReconnect),
            new HoldingRelay("Codex 0.161.0", @"C:\Source\two", T0.AddMinutes(-1), CallInFlight: false, RelayReconnect.NewConversation),
            new HoldingRelay("Claude Code 2.1.290 (VS Code)", @"C:\Source\three", T0.AddMinutes(3), CallInFlight: false, RelayReconnect.None),
        ]);

    /// <summary>
    /// An update kept waiting by so many of each kind, all with ten minutes to go.
    /// </summary>
    private static UpdateHoldSnapshot Counted(int agents, int hidden, int visible, int closed = 0) => new(
        T0,
        UpdateHoldState.Held,
        "1.2.0",
        [.. Enumerable.Range(0, hidden).Select(index => new HoldingSession($@"C:\work\hidden-{index}", null, T0.AddMinutes(10)))],
        [.. Enumerable.Range(0, visible).Select(index => new HoldingSession($@"C:\work\window-{index}", null, T0.AddMinutes(10)))],
        [.. Enumerable.Range(0, agents).Select(index => new HoldingRelay("Claude Code", null, T0.AddMinutes(10), CallInFlight: false, RelayReconnect.None))])
    {
        SessionsWithNoBrowser = [.. Enumerable.Range(0, closed).Select(index => new HoldingSession($@"C:\work\closed-{index}", null, T0.AddMinutes(10)))],
    };

    /// <summary>How many reconnects of one kind there are, and whether they have names.</summary>
    private static readonly (int Count, bool Named)[] States = [(0, false), (1, false), (2, false), (9, false), (99, false), (1, true), (2, true), (9, true), (99, true)];

    /// <summary>The three kinds of reconnect, in the order the line has them.</summary>
    private static readonly RelayReconnect[] Kinds = [RelayReconnect.McpReconnect, RelayReconnect.NewConversation, RelayReconnect.Unknown];

    /// <summary>Names for each kind: titles that a tab cuts off, and BrowserAI's own words with a folder in them.</summary>
    private static readonly ConversationName[][] Names =
    [
        [new("Refactor the session index for speed", IsTitle: true), new("Investigate the flaky test in CI", IsTitle: true), new("Claude Code in SixFive7-BrowserAI", IsTitle: false)],
        [new("Codex in SixFive7-BrowserAI", IsTitle: false), new("Review The Release Notes For 1.2.0", IsTitle: true), new("Write the migration guide", IsTitle: true)],
        [new("unnamed conversation in RegisterAI", IsTitle: false), new("Summarise the open issues", IsTitle: true), new("Plan the next release", IsTitle: true)],
    ];

    /// <summary>The commands a notification tells the user to type.</summary>
    private static readonly string[] Commands = ["/mcp"];

    /// <summary>
    /// Every notification BrowserAI has, with every combination of <see cref="States"/> for the three kinds.
    /// </summary>
    /// <param name="version">The version it is about.</param>
    /// <param name="earlier">The version before it, which a failed update leaves installed.</param>
    private static List<(string What, string Xml)> EveryToast(string version, string earlier)
    {
        var toasts = new List<(string What, string Xml)>();

        foreach (var terminals in States)
        {
            foreach (var codex in States)
            {
                foreach (var others in States)
                {
                    List<HoldingRelay> relays =
                    [
                        .. RelaysOf(Kinds[0], terminals, Names[0]),
                        .. RelaysOf(Kinds[1], codex, Names[1]),
                        .. RelaysOf(Kinds[2], others, Names[2]),
                    ];

                    var holds = new UpdateHoldSnapshot(T0, UpdateHoldState.Held, version, [], [], relays);

                    toasts.Add(($"ready, {terminals}, {codex}, {others}", UpdateToastContent.Ready(version, holds)));
                }
            }
        }

        var velopack = UpdateToasts.VelopackLogFor("velopack.BrowserAI.app");
        var own = UpdateToasts.Shortened(@"C:\Users\someone\AppData\Local\BrowserAI\logs", @"C:\Users\someone\AppData\Local");

        toasts.Add(("installing", UpdateToastContent.Installing(version)));
        toasts.Add(("installed", UpdateToastContent.Installed(version)));

        // The installed notification's reconnect line only counts.
        foreach (var (terminals, _) in States.Where(state => !state.Named))
        {
            foreach (var (codex, _) in States.Where(state => !state.Named))
            {
                foreach (var (others, _) in States.Where(state => !state.Named))
                {
                    List<RelayReconnect> ended =
                    [
                        .. Enumerable.Repeat(Kinds[0], terminals),
                        .. Enumerable.Repeat(Kinds[1], codex),
                        .. Enumerable.Repeat(Kinds[2], others),
                        RelayReconnect.None,
                    ];

                    toasts.Add(($"installed, {terminals}, {codex}, {others}", UpdateToastContent.Installed(version, ended)));
                }
            }
        }

        toasts.Add(("failed", UpdateToastContent.Failed(version, earlier, velopack, own)));
        toasts.Add(("broken install", InstallToastContent.Broken()));

        return toasts;
    }

    /// <summary>So many conversations of one kind, of which the first ones get the names.</summary>
    private static IEnumerable<HoldingRelay> RelaysOf(RelayReconnect kind, (int Count, bool Named) state, ConversationName[] names) =>
        Enumerable.Range(0, state.Count).Select(index => new HoldingRelay(
            "Claude Code 2.1.296",
            @"C:\Source\BrowserAI",
            T0.AddMinutes(5),
            CallInFlight: false,
            kind,
            Label: state.Named && index < names.Length ? names[index] : null));

    private static XDocument Load(string xml) => XDocument.Parse(xml);

    /// <summary>A list as one line, so that a failed comparison shows both sides.</summary>
    private static string Joined<T>(IEnumerable<T> items) => string.Join(" | ", items);

    private static List<string> Texts(XDocument toast) =>
        [.. toast.Descendants("binding").Single().Elements("text").Select(text => text.Value)];

    private static List<string> Buttons(XDocument toast) =>
        [.. toast.Descendants("action").Select(action => (string?)action.Attribute("content") ?? string.Empty)];

    private static List<ToastClick> Clicks(XDocument toast) =>
        [.. toast.Descendants("action").Select(action => UpdateToastContent.Parse((string?)action.Attribute("arguments")))];

    /// <summary>A bound field in the XML: <c>{name}</c>.</summary>
    [GeneratedRegex(@"\{([A-Za-z]+)\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    /// <summary>A title in straight quotes.</summary>
    [GeneratedRegex("\"[^\"]*\"", RegexOptions.CultureInvariant)]
    private static partial Regex QuotedName();
}
