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
        rig.Sessions.Open(new ListedSession(@"C:\work\hidden", "reads the docs", Visible: false, began + TimeSpan.FromMinutes(7)));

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

    /// <summary>A look that fails stops no update, and one that never answers stops it for thirty seconds and is told to end.</summary>
    [Test]
    public async Task ALookThatFailsOrNeverAnswersStopsNoUpdate()
    {
        using var failing = Staged();

        failing.Folder.Failure = new UnauthorizedAccessException("not yours");

        _ = await failing.StartAsync();

        await Assert.That(failing.EventsStartingWith("apply").Count).IsEqualTo(1);

        using var hanging = Staged();

        hanging.Folder.Waits = new TaskCompletionSource<ProgramInTheWay?>();

        _ = await hanging.StartAsync();

        await Assert.That(hanging.Folder.Looks).IsEqualTo(1);

        hanging.Clock.Advance(UpdateBudgets.InstallFolderLookBound - OneTick);

        await Assert.That(OtherThanChecks(hanging)).IsEmpty();
        await Assert.That(hanging.Folder.Token.IsCancellationRequested).IsFalse();

        hanging.Clock.Advance(OneTick);

        // The bound ends the wait on a thread of the pool, and what follows is due on the clock.
        await BackgroundServerRig.WaitUntilAsync(
            () =>
            {
                hanging.Settle();
                return hanging.EventsStartingWith("apply").Count is 1;
            },
            "a look that never answered kept the update away");

        await Assert.That(hanging.Logged(79)).IsTrue().Because("event 79 says the look took too long");
        await Assert.That(hanging.Folder.Token.IsCancellationRequested).IsTrue();
        await Assert.That(hanging.Folder.Looks).IsEqualTo(1);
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
