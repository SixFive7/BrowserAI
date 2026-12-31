// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Proxy;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// What the update core does when a program has something in the program folder open: nothing ends
/// for it, the page is told which program it is, and it looks again later.
/// </summary>
/// <remarks>The look itself is a double here; <see cref="InstallFolderLookTests"/> tests it.</remarks>
internal sealed class ProgramInTheWayTests
{
    private const string Held = @"C:\app\current\payload";

    private static readonly TimeSpan OneTick = TimeSpan.FromTicks(ManualClock.OneTick);

    private static readonly ProgramInTheWay Program = new("cmd.exe", Held);

    /// <summary>
    /// With a program in the way no app is asked, no session closes, no toast is raised and no try is
    /// counted. After ten minutes it looks again, and installs at the first look that finds nobody.
    /// </summary>
    [Test]
    public async Task NothingEndsForAnUpdateAProgramBlocksAndItIsLookedAtAgainAfterTenMinutes()
    {
        using var rig = Staged();
        var began = rig.Clock.GetUtcNow();

        rig.Folder.InTheWay = Program;
        rig.Relays.Connect(Relay(rig, "a", began - TimeSpan.FromMinutes(1)));
        rig.Relays.Answer = _ => new RelayReadiness(true, began, CallInFlight: false);

        var updates = await rig.StartAsync();

        await Assert.That(OtherThanChecks(rig)).IsEmpty();
        await Assert.That(rig.Folder.Looks).IsEqualTo(1);
        await Assert.That((await rig.Tries.ReadAsync()).Last).IsNull().Because("a look is not a try");
        await Assert.That(rig.Logged(78)).IsTrue().Because("event 78 names the program and what it has open");

        // The page is told which program it is and when BrowserAI looks again.
        var again = began + TimeSpan.FromMinutes(10);

        await Assert.That((await updates.ReadAsync()).InTheWay).IsEqualTo(new UpdateObstacle(Program, again));
        await Assert.That(updates.ReadCountdown().WaitAt(began)).IsEqualTo(new UpdateWaitReading(UpdateWait.ProgramInTheWay, again));

        // Nothing brings the look forward, and at its moment it is made again.
        updates.Changed();
        rig.Clock.Advance(TimeSpan.FromMinutes(10) - OneTick);

        await Assert.That(rig.Folder.Looks).IsEqualTo(1);

        rig.Clock.Advance(OneTick);

        await Assert.That(rig.Folder.Looks).IsEqualTo(2);
        await Assert.That(OtherThanChecks(rig)).IsEmpty();
        await Assert.That(updates.ReadCountdown().InTheWay?.LooksAgainAt).IsEqualTo(again + TimeSpan.FromMinutes(10));

        // The program has closed it.
        rig.Folder.InTheWay = null;
        rig.Clock.Advance(TimeSpan.FromMinutes(10));

        await Assert.That(rig.Folder.Looks).IsEqualTo(3);
        await Assert.That(string.Join('|', rig.EventsStartingWith("ask"))).IsEqualTo("ask a 1.2.0");
        await Assert.That(rig.EventsStartingWith("apply").Count).IsEqualTo(1);
    }

    /// <summary>
    /// "Install now" with a program in the way answers with that program and what it has open, and
    /// closes nothing. The next one looks again at once.
    /// </summary>
    [Test]
    public async Task InstallNowNamesTheProgramInTheWayAndClosesNothing()
    {
        using var rig = Staged();
        var began = rig.Clock.GetUtcNow();

        rig.Relays.Connect(Relay(rig, "a", began + TimeSpan.FromMinutes(5)));
        rig.Sessions.Open(@"C:\work\hidden", "reads the docs", visible: false, closesAt: began + TimeSpan.FromMinutes(7));

        var updates = await rig.StartAsync();

        // It waits for the app and the browser, so nobody looked, and the toast says it waits.
        await Assert.That(string.Join('|', OtherThanChecks(rig))).IsEqualTo("toast ready 1.2.0");
        await Assert.That(rig.Folder.Looks).IsEqualTo(0);

        rig.Folder.InTheWay = Program;

        var answer = await updates.InstallNowAsync("1.2.0", CancellationToken.None);

        await Assert.That(answer).IsEqualTo($"cmd.exe has {Held} open, so BrowserAI 1.2.0 cannot be installed now. Nothing was closed. Close it there and install again, or leave it: BrowserAI looks again by itself after 10 minutes, once nothing uses it.");
        await Assert.That(string.Join('|', OtherThanChecks(rig))).IsEqualTo("toast ready 1.2.0");
        await Assert.That((await rig.Tries.ReadAsync()).Last).IsNull();
        await Assert.That(updates.ReadCountdown().State).IsEqualTo(UpdateHoldState.Held);
        await Assert.That(updates.ReadCountdown().InTheWay).IsEqualTo(new UpdateObstacle(Program, began + TimeSpan.FromMinutes(10)));

        rig.Folder.InTheWay = null;

        await Assert.That(await updates.InstallNowAsync("1.2.0", CancellationToken.None)).IsNull();
        await Assert.That(rig.Folder.Looks).IsEqualTo(2);
        await Assert.That(rig.EventsStartingWith("close sessions").Count).IsEqualTo(1);
        await Assert.That(rig.EventsStartingWith("apply").Count).IsEqualTo(1);
    }

    /// <summary>
    /// A look that did not get to its end is no clear folder: nothing is closed for it, and it is made again
    /// after ten minutes. The third in a row lets the update go on, and it starts to count again after one
    /// that did get there.
    /// </summary>
    [Test]
    public async Task ALookThatDoesNotFinishKeepsTheUpdateWaitingAndTheThirdLetsItGoOn()
    {
        using var rig = Staged();
        var began = rig.Clock.GetUtcNow();

        rig.Folder.Failure = new UnauthorizedAccessException("not yours");

        var updates = await rig.StartAsync();

        await Assert.That(rig.Folder.Looks).IsEqualTo(1);
        await Assert.That(OtherThanChecks(rig)).IsEmpty();
        await Assert.That(rig.Logged(80)).IsTrue().Because("event 80 says that the look did not get to its end");
        await Assert.That(updates.ReadCountdown().InTheWay).IsEqualTo(new UpdateObstacle(null, began + TimeSpan.FromMinutes(10)));

        // Install now waits for it too, and says so.
        await Assert.That(await updates.InstallNowAsync("1.2.0", CancellationToken.None)).StartsWith("BrowserAI could not find out whether another program is in the way");
        await Assert.That(OtherThanChecks(rig)).IsEmpty();

        // One that finished in between starts the count again.
        rig.Folder.Failure = null;
        rig.Folder.InTheWay = Program;
        rig.Clock.Advance(TimeSpan.FromMinutes(10));

        await Assert.That(rig.Folder.Looks).IsEqualTo(3);

        rig.Folder.InTheWay = null;
        rig.Folder.Finishes = false;

        for (var look = 4; look < 6; look++)
        {
            rig.Clock.Advance(TimeSpan.FromMinutes(10));

            await Assert.That(rig.Folder.Looks).IsEqualTo(look);
            await Assert.That(OtherThanChecks(rig)).IsEmpty();
            await Assert.That(rig.Logged(81)).IsFalse();
        }

        rig.Clock.Advance(TimeSpan.FromMinutes(10));

        await Assert.That(rig.Folder.Looks).IsEqualTo(6);
        await Assert.That(rig.Logged(81)).IsTrue().Because("event 81 says that the update goes on without the answer");
        await Assert.That(rig.EventsStartingWith("apply").Count).IsEqualTo(1);
    }

    /// <summary>A look that never answers is given up after thirty seconds, is told to end, and counts as one that did not finish.</summary>
    [Test]
    public async Task ALookThatNeverAnswersIsGivenUpAfterThirtySeconds()
    {
        using var hanging = Staged();

        hanging.Folder.Waits = new TaskCompletionSource<InstallFolderReading>();

        var updates = await hanging.StartAsync();

        await Assert.That(hanging.Folder.Looks).IsEqualTo(1);

        hanging.Clock.Advance(UpdateBudgets.InstallFolderLookBound - OneTick);

        await Assert.That(OtherThanChecks(hanging)).IsEmpty();
        await Assert.That(hanging.Folder.Token.IsCancellationRequested).IsFalse();

        hanging.Clock.Advance(OneTick);

        // The bound ends the wait on a thread of the pool.
        await WaitUntilAsync(() => hanging.Logged(80), "a look that never answered was not given up");

        await Assert.That(hanging.Logged(79)).IsTrue().Because("event 79 says the look took too long");
        await Assert.That(hanging.Folder.Token.IsCancellationRequested).IsTrue();
        await Assert.That(updates.ReadCountdown().InTheWay?.By).IsNull();
        await Assert.That(updates.ReadCountdown().InTheWay).IsNotNull();
        await Assert.That(OtherThanChecks(hanging)).IsEmpty();
    }

    /// <summary>
    /// A session inside the program folder keeps the update waiting, by itself and through "Install now", and
    /// both name its folder.
    /// </summary>
    [Test]
    public async Task ASessionInTheProgramFolderKeepsTheUpdateWaiting()
    {
        using var rig = Staged();

        rig.Folder.Session = @"C:\app\current\work";

        var updates = await rig.StartAsync();

        await Assert.That(OtherThanChecks(rig)).IsEmpty();
        await Assert.That(rig.Logged(82)).IsTrue().Because("event 82 names the session's folder");
        await Assert.That(updates.ReadCountdown().InTheWay?.Session).IsEqualTo(@"C:\app\current\work");
        await Assert.That(await updates.InstallNowAsync("1.2.0", CancellationToken.None))
            .IsEqualTo(
                @"The session in C:\app\current\work is inside BrowserAI's own program folder, and installing BrowserAI 1.2.0 would delete it. So nothing was installed, and nothing was closed. "
                + "Move that folder to another place once its browser is closed and the conversation that used it has ended, or have an agent destroy the session. Then install again.");
        await Assert.That(OtherThanChecks(rig)).IsEmpty();

        // However often it looks, the session stays.
        rig.Clock.Advance(TimeSpan.FromHours(1));

        await Assert.That(OtherThanChecks(rig)).IsEmpty();

        rig.Folder.Session = null;
        rig.Clock.Advance(TimeSpan.FromMinutes(10));

        await Assert.That(rig.EventsStartingWith("apply").Count).IsEqualTo(1);
    }

    /// <summary>
    /// An update never goes on over a program folder that was not looked through for sessions, however often the look
    /// runs out of time. A session that was seen there stays in the way until a look that got to its end does not find
    /// it.
    /// </summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AnUpdateNeverGoesOnBeforeTheFolderWasLookedThroughForSessions(bool seen)
    {
        const string Session = @"C:\app\current\work\one";

        using var rig = Staged();

        rig.Folder.Session = seen ? Session : null;
        rig.Folder.NeverAnswers = !seen;

        var updates = await rig.StartAsync();

        if (seen)
        {
            await Assert.That(updates.ReadCountdown().InTheWay?.Session).IsEqualTo(Session);

            rig.Folder.NeverAnswers = true;
            rig.Clock.Advance(UpdateBudgets.InstallFolderLookAgain);
        }

        for (var look = 1; look <= UpdateBudgets.UnfinishedLooks + 2; look++)
        {
            var wanted = look;

            rig.Clock.Advance(UpdateBudgets.InstallFolderLookBound);

            // The bound ends the wait on a thread of the pool.
            await WaitUntilAsync(
                () => rig.Log.Records.Count(static record => record.EventId.Id is 79) == wanted && updates.ReadCountdown().InTheWay is not null,
                $"look {look} was not given up, or the update went on after it");

            await Assert.That(updates.ReadCountdown().InTheWay?.Session).IsEqualTo(seen ? Session : null);
            await Assert.That(OtherThanChecks(rig)).IsEmpty();

            // A look that does not answer makes one timer, that of its bound.
            var bounds = rig.Clock.TimersCreated;

            await LookAgainAsync(rig, () => rig.Clock.TimersCreated > bounds);
        }

        // The disk answers again.
        rig.Folder.Session = Session;
        rig.Folder.NeverAnswers = false;
        rig.Clock.Advance(UpdateBudgets.InstallFolderLookBound);
        await WaitUntilAsync(
            () => rig.Log.Records.Count(static record => record.EventId.Id is 79) == UpdateBudgets.UnfinishedLooks + 3 && updates.ReadCountdown().InTheWay is not null,
            "the last look was not given up");

        // What was in the way counts until the next look, so a session is there only once that look found it.
        await LookAgainAsync(rig, () => updates.ReadCountdown().InTheWay?.Session is not null);

        await Assert.That(updates.ReadCountdown().InTheWay?.Session).IsEqualTo(Session);
        await Assert.That(OtherThanChecks(rig)).IsEmpty();

        // And the session has been moved.
        rig.Folder.Session = null;
        rig.Clock.Advance(UpdateBudgets.InstallFolderLookAgain);

        await Assert.That(rig.EventsStartingWith("apply").Count).IsEqualTo(1);
    }

    /// <summary>
    /// A program that "Install now" finds in the way while the apps are being asked calls that question off:
    /// no app loses BrowserAI, and the yes that comes afterwards starts nothing.
    /// </summary>
    [Test]
    public async Task AProgramFoundWhileTheAppsAreAskedCallsTheQuestionOff()
    {
        using var rig = Staged();
        var began = rig.Clock.GetUtcNow();

        rig.Relays.Connect(Relay(rig, "a", began - TimeSpan.FromMinutes(1)));

        var updates = await rig.StartAsync();

        await Assert.That(string.Join('|', OtherThanChecks(rig))).IsEqualTo("ask a 1.2.0");

        rig.Folder.InTheWay = Program;

        await Assert.That(await updates.InstallNowAsync("1.2.0", CancellationToken.None)).StartsWith("cmd.exe has ");

        _ = rig.Relays.AnswerLater("a", new RelayReadiness(true, began, CallInFlight: false));
        rig.Settle();

        await Assert.That(string.Join('|', OtherThanChecks(rig))).IsEqualTo("ask a 1.2.0|call off 1.2.0");
        await Assert.That(updates.ReadCountdown().State).IsEqualTo(UpdateHoldState.Held);
    }

    /// <summary>
    /// An app that starts to work during the look keeps the update waiting, and a new look is made
    /// before anybody is asked.
    /// </summary>
    [Test]
    public async Task AnAnswerOfALookIsGoodForTheMomentItWasGivenAndNoLonger()
    {
        using var rig = Staged();
        var began = rig.Clock.GetUtcNow();

        rig.Folder.During = () => rig.Relays.Connect(Relay(rig, "a", began + TimeSpan.FromMinutes(5)));
        rig.Relays.Answer = _ => new RelayReadiness(true, began, CallInFlight: false);

        _ = await rig.StartAsync();

        await Assert.That(rig.Folder.Looks).IsEqualTo(1);
        await Assert.That(string.Join('|', OtherThanChecks(rig))).IsEqualTo("toast ready 1.2.0");

        rig.Folder.During = null;
        rig.Folder.InTheWay = Program;
        rig.Clock.Advance(TimeSpan.FromMinutes(5));

        await Assert.That(rig.Folder.Looks).IsEqualTo(2);
        await Assert.That(rig.EventsStartingWith("ask")).IsEmpty();
        await Assert.That(rig.EventsStartingWith("apply")).IsEmpty();
    }

    /// <summary>Moves the clock to the next look, and runs what is due until that look was made.</summary>
    /// <remarks>
    /// The thread of the pool that gave the last look up asks for the next one, and it can do that after the clock
    /// has moved. What it asks for is then due at once, and runs only when the clock is moved again.
    /// </remarks>
    private static async Task LookAgainAsync(BackgroundUpdateRig rig, Func<bool> looked)
    {
        rig.Clock.Advance(UpdateBudgets.InstallFolderLookAgain);

        await WaitUntilAsync(
            () =>
            {
                rig.Settle();
                return looked();
            },
            "the next look was never made");
    }

    /// <summary>A rig with a package an earlier run downloaded, which its source still offers.</summary>
    private static BackgroundUpdateRig Staged()
    {
        var rig = new BackgroundUpdateRig();

        rig.Client.StagedCandidate = BackgroundUpdateRig.Candidate("1.2.0");
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");
        return rig;
    }

    private static RelayState Relay(BackgroundUpdateRig rig, string id, DateTimeOffset idleAt)
    {
        ArgumentNullException.ThrowIfNull(rig);

        return new RelayState(id, KnownClients.ClaudeCode, "2.1.300", @"C:\project", idleAt, CallInFlight: false);
    }

    /// <summary>Everything the doubles were asked but the checks for an update.</summary>
    private static List<string> OtherThanChecks(BackgroundUpdateRig rig) => [.. rig.Events.Where(static entry => entry is not "check")];
}
