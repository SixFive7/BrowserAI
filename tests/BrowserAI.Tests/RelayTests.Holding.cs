// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Proxy;
using BrowserAI.Relay;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>Calls the relay holds while it has no background, and how each is answered.</summary>
internal sealed partial class RelayTests
{
    private static readonly TimeSpan OneTick = TimeSpan.FromTicks(ManualClock.OneTick);

    /// <summary>
    /// Held calls are passed on in the order they arrived, once the background has answered the
    /// greeting and the client's own <c>initialize</c>. The relay replays that under an id of its own,
    /// and its answer never reaches the client.
    /// </summary>
    [Test]
    public async Task HeldCallsArePassedOnInArrivalOrderAfterTheGreetingAndTheReplay()
    {
        await using var rig = RelayRig.Start();
        rig.Finder.Absence = new BackgroundAbsence.Starting();

        _ = await rig.InitializeAsync(KnownClients.ClaudeCode, "2.1.290");
        _ = await rig.ListAsync();
        await rig.SettledAsync();

        var first = RelayRig.CallFrame("1");
        var second = RelayRig.CallFrame("\"two\"");
        await rig.SendAsync(first);
        await rig.SendAsync(second);

        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        var background = rig.Finder.Offer();
        await rig.StepAsync(RelayConstants.LookWhileHolding);

        var hello = await background.NextAsync();
        await background.SendAsync(Frames.HelloAnswer(hello.IdText!, FakeBackground.Pid));

        // The client's own initialize, every byte of it, under the relay's id.
        var replay = await background.NextAsync();

        await Assert.That(replay.IdText).StartsWith(RelayWire.IdPrefix);
        await Assert.That(replay.Text).IsEqualTo(
            RelayRig.InitializeFrame(KnownClients.ClaudeCode, "2.1.290").Replace("\"id\":0", $"\"id\":\"{replay.IdText}\"", StringComparison.Ordinal));

        await background.SendAsync(Frames.ReplayAnswer(replay.IdText!));

        await Assert.That((await background.NextAsync()).Method).IsEqualTo("notifications/initialized");
        await PassedOnAfterWaitingAsync(rig, background, first, RelayConstants.LookWhileHolding);
        await PassedOnAfterWaitingAsync(rig, background, second, RelayConstants.LookWhileHolding);

        await background.SendAsync("""{"jsonrpc":"2.0","id":1,"result":{"content":[]}}""");
        await background.SendAsync("""{"jsonrpc":"2.0","id":"two","result":{"content":[]}}""");

        // The replay's answer went nowhere: the client's next frames are the two answers.
        await Assert.That((await rig.NextAsync()).IdText).IsEqualTo("1");
        await Assert.That((await rig.NextAsync()).IdText).IsEqualTo("two");
        await Assert.That(await rig.BarrierAsync()).IsEmpty();
    }

    /// <summary>
    /// The first call of a connection that never asked for the tool list is refused at once with the
    /// stale-list sentence, also when no background is there. The call after it is held, and passed on
    /// once a background appears.
    /// </summary>
    /// <remarks>
    /// The refusal comes before the hold: the call may have been made from a list another BrowserAI
    /// gave, and holding it would only run it later from the same list.
    /// </remarks>
    [Test]
    public async Task AFirstCallWithNoToolListAndNoBackgroundIsRefusedAtOnceAndTheNextIsHeld()
    {
        await using var rig = RelayRig.Start();
        rig.Finder.Absence = new BackgroundAbsence.Starting();

        _ = await rig.InitializeAsync(KnownClients.ClaudeCode, "2.1.290");
        await rig.SettledAsync();

        await rig.SendAsync(RelayRig.CallFrame("1"));

        var answered = await rig.BarrierAsync();

        await Assert.That(answered.Count).IsEqualTo(2).Because("the first call was held, not refused");
        await Assert.That(answered[0].Method).IsEqualTo("notifications/tools/list_changed");
        await Assert.That(answered[1].IdText).IsEqualTo("1");
        await Assert.That(answered[1].IsToolError).IsTrue();
        await Assert.That(answered[1].ToolText).IsEqualTo(SessionErrors.ToolListPredatesThisServer(
            "browser_navigate",
            RelayRig.Facts.Build,
            KnownClients.ClaudeCode,
            ToolSignatures.From(RelayRig.ToolList())));

        // Once: the next is held, and nothing answers it while no background is there.
        var second = RelayRig.CallFrame("2");
        await rig.SendAsync(second);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        // A background appears, and the held call is the first thing it is passed.
        var background = rig.Finder.Offer();
        await rig.StepAsync(RelayConstants.LookWhileHolding);

        var hello = await background.NextAsync();
        await background.SendAsync(Frames.HelloAnswer(hello.IdText!, FakeBackground.Pid));

        var replay = await background.NextAsync();
        await background.SendAsync(Frames.ReplayAnswer(replay.IdText!));

        await Assert.That((await background.NextAsync()).Method).IsEqualTo("notifications/initialized");
        await PassedOnAfterWaitingAsync(rig, background, second, RelayConstants.LookWhileHolding);
    }

    /// <summary>A held call the client cancels is dropped, and is never answered or passed on.</summary>
    [Test]
    public async Task AHeldCallTheClientCancelsIsDroppedWithNoAnswer()
    {
        await using var rig = RelayRig.Start();
        rig.Finder.Absence = new BackgroundAbsence.Starting();

        _ = await rig.InitializeAsync();
        _ = await rig.ListAsync();
        await rig.SettledAsync();

        await rig.SendAsync(RelayRig.CallFrame("1"));
        var kept = RelayRig.CallFrame("2");
        await rig.SendAsync(kept);
        await rig.SendAsync(RelayRig.CancelFrame("1"));

        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        var background = rig.Finder.Offer();
        await rig.StepAsync(RelayConstants.LookWhileHolding);
        _ = await background.GreetAsync();

        await PassedOnAfterWaitingAsync(rig, background, kept, RelayConstants.LookWhileHolding);

        await background.SendAsync("""{"jsonrpc":"2.0","id":2,"result":{"content":[]}}""");
        await Assert.That((await rig.NextAsync()).IdText).IsEqualTo("2");

        // Past the hold bound as well: the cancelled call has no answer coming at all.
        await rig.StepAsync(RelayConstants.HoldBound);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();
    }

    /// <summary>
    /// A held call is answered at its deadline and not a tick before, with what the finder says then:
    /// the task disabled, missing or neither, a clean end, a process that never opened its pipe, or a pipe
    /// with every place taken, which is a slow background's and nobody's to end.
    /// </summary>
    /// <remarks>
    /// A process with no pipe gets a sentence of its own and not the hang's: a Start Menu start ends a
    /// hung background through its pipe, and this one has none.
    /// </remarks>
    [Test]
    public async Task AHeldCallIsAnsweredAtItsDeadlineWithWhatTheFinderSaysAndNotATickBefore()
    {
        const string Tool = "browser_navigate";
        const string TaskName = FakeBackgroundFinder.TaskName;
        const string Detail = "The task last ran at sign-in and exited 0.";
        const string Whose = @"That account is 'PC\bob'.";
        var held = RelayConstants.HoldBound;

        (BackgroundAbsence Absence, string Row, string Expected)[] cases =
        [
            (new BackgroundAbsence.NotRunning(TaskState.Disabled, TaskName, null), nameof(RelayErrors.NotRunning), RelayErrors.NotRunning(Tool, TaskState.Disabled, TaskName, null, held)),
            (new BackgroundAbsence.NotRunning(TaskState.Missing, TaskName, null), nameof(RelayErrors.NotRunning), RelayErrors.NotRunning(Tool, TaskState.Missing, TaskName, null, held)),
            (new BackgroundAbsence.NotRunning(TaskState.Ready, TaskName, Detail), nameof(RelayErrors.NotRunning), RelayErrors.NotRunning(Tool, TaskState.Ready, TaskName, Detail, held)),
            (new BackgroundAbsence.NotRunning(TaskState.Unknown, TaskName, null), nameof(RelayErrors.NotRunning), RelayErrors.NotRunning(Tool, TaskState.Unknown, TaskName, null, held)),
            (new BackgroundAbsence.NotRunning(TaskState.Ready, TaskName, Detail) { AfterAnUpdate = true }, nameof(RelayErrors.StartsAfterAnUpdate), RelayErrors.StartsAfterAnUpdate(Tool, held)),
            (new BackgroundAbsence.NotRunning(TaskState.Unknown, TaskName, null) { AfterAnUpdate = true }, nameof(RelayErrors.StartsAfterAnUpdate), RelayErrors.StartsAfterAnUpdate(Tool, held)),
            (new BackgroundAbsence.NotRunning(TaskState.Disabled, TaskName, null) { AfterAnUpdate = true }, nameof(RelayErrors.NotRunning), RelayErrors.NotRunning(Tool, TaskState.Disabled, TaskName, null, held)),
            (new BackgroundAbsence.NotRunning(TaskState.Missing, TaskName, null) { AfterAnUpdate = true }, nameof(RelayErrors.NotRunning), RelayErrors.NotRunning(Tool, TaskState.Missing, TaskName, null, held)),
            (new BackgroundAbsence.NotRunning(TaskState.NotOurs, TaskName, Whose), nameof(RelayErrors.NotRunning), RelayErrors.NotRunning(Tool, TaskState.NotOurs, TaskName, Whose, held)),
            (new BackgroundAbsence.CleanEnd(), nameof(RelayErrors.NotRunning), RelayErrors.NotRunning(Tool, TaskState.Unknown, string.Empty, null, held)),
            (new BackgroundAbsence.Starting(4321, DateTimeOffset.UnixEpoch - RelayConstants.HangBound), nameof(RelayErrors.NoPipe), RelayErrors.NoPipe(Tool, 4321, RelayRig.LogPath, held)),
            (new BackgroundAbsence.PipeIsOpen(), nameof(RelayErrors.SlowToAnswer), RelayErrors.SlowToAnswer(Tool, held)),
        ];

        foreach (var (absence, row, expected) in cases)
        {
            await answeredAtTheDeadlineAsync(absence, row, expected);
        }

        // A local function, so each case has a rig of its own and disposes it.
        static async Task answeredAtTheDeadlineAsync(BackgroundAbsence absence, string row, string expected)
        {
            await using var rig = RelayRig.Start();
            rig.Finder.Absence = absence;

            _ = await rig.InitializeAsync(KnownClients.Codex);
            _ = await rig.ListAsync();
            await rig.SettledAsync();

            await rig.SendAsync(RelayRig.CallFrame("1"));
            await Assert.That(await rig.BarrierAsync()).IsEmpty();

            await rig.StepAsync(RelayConstants.HoldBound - OneTick);
            await Assert.That(await rig.BarrierAsync()).IsEmpty();

            await rig.StepAsync(OneTick);
            var answered = await rig.NextAsync();

            await Assert.That(answered.IdText).IsEqualTo("1");
            await Assert.That(answered.IsToolError).IsTrue();
            Match(answered.ToolText, row, expected);

            // Asked when the call arrived, and again at its deadline.
            await Assert.That(rig.Finder.Explained.Count).IsGreaterThanOrEqualTo(2);
        }
    }

    /// <summary>
    /// The start after an update can take minutes, and BrowserAI goes on asking for it by itself. The agent is told to
    /// come back, and no person is called. The sentence is written out here and not taken from the catalogue.
    /// </summary>
    [Test]
    public async Task AfterAnUpdateTheAgentIsToldThatBrowserAiMayStillStartByItselfAndTheNextCallGoesThrough()
    {
        await using var rig = RelayRig.Start();
        rig.Finder.Absence = new BackgroundAbsence.NotRunning(TaskState.Ready, FakeBackgroundFinder.TaskName, null) { AfterAnUpdate = true };

        _ = await rig.InitializeAsync();
        _ = await rig.ListAsync();
        await rig.SettledAsync();

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That(await rig.BarrierAsync()).IsEmpty();
        await rig.StepAsync(RelayConstants.HoldBound);

        await Assert.That((await OnlyAnswerAsync(rig, "1")).ToolText).IsEqualTo(
            "BrowserAI's background process ended to install an update, and the next one did not start in the 45 seconds this call was held, so 'browser_navigate' was NOT run: nothing reached a browser. "
            + "BrowserAI may still start it by itself, which can take some minutes on a busy PC: wait a minute, and then call again. Do not start BrowserAI or change its task yourself.");

        var second = RelayRig.CallFrame("2");
        await rig.SendAsync(second);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        var background = rig.Finder.Offer();
        await rig.StepAsync(RelayConstants.LookWhileHolding);
        _ = await background.GreetAsync();
        await PassedOnAfterWaitingAsync(rig, background, second, RelayConstants.LookWhileHolding);
    }

    /// <summary>
    /// While the relay's own look for the pipe is under way nobody is asked to end the background, however long its process
    /// runs: on a busy PC that look can have the pipe already. Once it is through, the next call goes on.
    /// </summary>
    [Test]
    public async Task NobodyIsAskedToEndABackgroundWhileTheRelaysOwnLookForItsPipeIsUnderWay()
    {
        await using var rig = RelayRig.Start();
        rig.Finder.Absence = new BackgroundAbsence.Starting(4321, DateTimeOffset.UnixEpoch - RelayConstants.HangBound);

        _ = await rig.InitializeAsync();
        _ = await rig.ListAsync();
        await rig.SettledAsync();

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That(await rig.BarrierAsync()).IsEmpty();
        await rig.SettledAsync();

        // The rig's own step waits for a look that is under way, so the test moves the clock itself.
        rig.Finder.HoldLooks();
        var background = rig.Finder.Offer();
        rig.Clock.Advance(RelayConstants.LookWhileHolding);
        await rig.Finder.LookWaiting.WaitAsync(TestDefaults.InProcessHang);
        rig.Clock.Advance(RelayConstants.HoldBound - RelayConstants.LookWhileHolding);

        var answered = await rig.NextAsync();

        await Assert.That(answered.IdText).IsEqualTo("1");
        await Assert.That(answered.ToolText).DoesNotContain("Task Manager");
        Match(answered.ToolText, nameof(RelayErrors.NoReasonYet), RelayErrors.NoReasonYet("browser_navigate", RelayConstants.HoldBound));

        rig.Finder.ReleaseLooks();
        _ = await background.GreetAsync();

        var second = RelayRig.CallFrame("2");
        await rig.SendAsync(second);
        await Assert.That((await NextAboutCallsAsync(background)).Text).IsEqualTo(second);
    }

    /// <summary>
    /// A missing task is answered with what a Start Menu start registers it again from, and with what
    /// is left when it cannot: a reinstall.
    /// </summary>
    /// <remarks>
    /// A start registers a missing task only from the copy the install saved, and only when it can
    /// read that copy and the Task Scheduler takes it. The sentence is written out here and not taken
    /// from the catalogue.
    /// </remarks>
    [Test]
    public async Task AMissingTaskIsAnsweredWithTheStartThatMakesItAgain()
    {
        await using var rig = RelayRig.Start();
        rig.Finder.Absence = new BackgroundAbsence.NotRunning(TaskState.Missing, FakeBackgroundFinder.TaskName, null);

        _ = await rig.InitializeAsync(KnownClients.Codex);
        _ = await rig.ListAsync();
        await rig.SettledAsync();

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        await rig.StepAsync(RelayConstants.HoldBound);
        var answered = await rig.NextAsync();

        await Assert.That(answered.IdText).IsEqualTo("1");
        await Assert.That(answered.ToolText).IsEqualTo(
            "BrowserAI's background process is not running, and none started in the 45 seconds this call was held, so 'browser_navigate' was NOT run: nothing reached a browser. "
            + $"Its scheduled task, '{FakeBackgroundFinder.TaskName}', is missing, so nothing starts BrowserAI at sign-in. "
            + "The person at this computer needs to start BrowserAI from the Start Menu, which makes the task again and starts BrowserAI. "
            + "If that fails, BrowserAI shows them why and what to do. "
            + "Only that person can do this: do not start BrowserAI or change its task yourself, and do not retry this call until they have.");

        Match(answered.ToolText, nameof(RelayErrors.NotRunning), RelayErrors.NotRunning("browser_navigate", TaskState.Missing, FakeBackgroundFinder.TaskName, null, RelayConstants.HoldBound));
    }

    /// <summary>
    /// An installed build whose task has no name is told that BrowserAI needs installing again, and is
    /// not sent to the Start Menu: without a name, a Start Menu start finds no task to run.
    /// </summary>
    [Test]
    public async Task AnInstallWhoseTaskHasNoNameIsToldToInstallAgainAndNotSentToTheStartMenu()
    {
        await using var rig = RelayRig.Start();
        rig.Finder.Absence = new BackgroundAbsence.NotRunning(TaskState.Unnamed, string.Empty, null);

        _ = await rig.InitializeAsync(KnownClients.Codex);
        _ = await rig.ListAsync();
        await rig.SettledAsync();

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        await rig.StepAsync(RelayConstants.HoldBound);
        var answered = await rig.NextAsync();

        await Assert.That(answered.IdText).IsEqualTo("1");
        await Assert.That(answered.ToolText).DoesNotContain("Start Menu");
        await Assert.That(answered.ToolText).Contains("needs to reinstall BrowserAI");
        Match(answered.ToolText, nameof(RelayErrors.NotRunning), RelayErrors.NotRunning("browser_navigate", TaskState.Unnamed, string.Empty, null, RelayConstants.HoldBound));
    }

    /// <summary>
    /// A recorded crash is answered at once, and so is every call that was already held when the crash
    /// became known, because only the person's Start Menu start brings BrowserAI back.
    /// </summary>
    [Test]
    public async Task ACrashIsAnsweredAtOnceAndSoIsEveryCallHeldBeforeIt()
    {
        await using var rig = RelayRig.Start();
        rig.Finder.Absence = new BackgroundAbsence.Starting();

        _ = await rig.InitializeAsync();
        _ = await rig.ListAsync();
        await rig.SettledAsync();

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        var at = new DateTimeOffset(2026, 10, 8, 13, 21, 17, TimeSpan.Zero);
        const string Log = @"C:\Data\BrowserAI-relay-tests\logs\browserai-20261008.log";
        rig.Finder.Absence = new BackgroundAbsence.Crashed(at, -1073741819, Log);

        await rig.SendAsync(RelayRig.CallFrame("2"));

        var first = await rig.NextAsync();
        var second = await rig.NextAsync();

        await Assert.That(first.IdText).IsEqualTo("1");
        await Assert.That(second.IdText).IsEqualTo("2");

        // Written out here and not taken from the catalogue.
        await Assert.That(first.ToolText).IsEqualTo(
            "BrowserAI's background process crashed at 2026-10-08T13:21:17.0000000+00:00 (exit code -1073741819). Nothing was run. "
            + @"The person at this computer needs to read C:\Data\BrowserAI-relay-tests\logs\browserai-20261008.log, report the bug at https://github.com/SixFive7/BrowserAI/issues, and then start BrowserAI from the Start Menu. "
            + "Only that person can restart it: do not start BrowserAI yourself, and do not retry this call until they have.");

        Match(second.ToolText, nameof(RelayErrors.Crashed), RelayErrors.Crashed(at, -1073741819, Log));

        // A crash that nobody saw was found later, which can be days: the log of that day need not have it.
        rig.Finder.Absence = new BackgroundAbsence.Crashed(at, null, Log);
        await rig.SendAsync(RelayRig.CallFrame("3"));
        var third = await rig.NextAsync();

        await Assert.That(third.ToolText).StartsWith(
            "BrowserAI's background process crashed, and was found gone at 2026-10-08T13:21:17.0000000+00:00. Nothing was run. "
            + @"The person at this computer needs to read C:\Data\BrowserAI-relay-tests\logs\browserai-20261008.log or an earlier day's log beside it, report the bug at ");
        Match(third.ToolText, nameof(RelayErrors.Crashed), RelayErrors.Crashed(at, null, Log));
    }

    /// <summary>
    /// A root the background refused is answered at once, with what was refused, why and the remedy,
    /// and so is every call held before it. It is never answered as a crash: that would send the
    /// person to a bug report for a setting, and to a start that is refused the same way.
    /// </summary>
    [Test]
    public async Task ARefusedRootIsAnsweredAtOnceWithWhatWasRefusedAndItsRemedy()
    {
        await using var rig = RelayRig.Start();
        rig.Finder.Absence = new BackgroundAbsence.Starting();

        _ = await rig.InitializeAsync();
        _ = await rig.ListAsync();
        await rig.SettledAsync();

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        const string Log = @"C:\Data\BrowserAI-relay-tests\logs\browserai-20261010.log";
        var refusal = new BrowserAI.Hosting.RootRefusal(
            BrowserAI.Hosting.JudgedRoot.Data,
            @"D:\Shared\BrowserAI",
            "it is outside this user's profile, so it is not per-user storage",
            @"give BrowserAI a data root under 'C:\Users\someone'. A build started with --data-root has to be handed a folder there.");

        rig.Finder.Absence = new BackgroundAbsence.RootRefused(refusal, Log);

        await rig.SendAsync(RelayRig.CallFrame("2"));

        var first = await rig.NextAsync();
        var second = await rig.NextAsync();

        await Assert.That(first.IdText).IsEqualTo("1");
        await Assert.That(second.IdText).IsEqualTo("2");

        // Written out here and not taken from the catalogue.
        await Assert.That(first.ToolText).IsEqualTo(
            @"BrowserAI's background process does not start, because it will not serve out of its data root 'D:\Shared\BrowserAI': it is outside this user's profile, so it is not per-user storage. "
            + "'browser_navigate' was NOT run: nothing reached a browser, and waiting cannot help, because every start of BrowserAI meets the same refusal until it is put right. "
            + @"The person at this computer needs to give BrowserAI a data root under 'C:\Users\someone'. A build started with --data-root has to be handed a folder there. "
            + "Only that person can do this: do not start BrowserAI or change its settings yourself.");
        await Assert.That(first.ToolText).DoesNotContain("crashed");
        await Assert.That(first.ToolText).DoesNotContain(RelayErrors.IssuesUrl);

        Match(second.ToolText, nameof(RelayErrors.RootRefused), RelayErrors.RootRefused("browser_navigate", refusal, Log));

        // A refusal whose parts did not reach the record names the log.
        rig.Finder.Absence = new BackgroundAbsence.RootRefused(null, Log);
        await rig.SendAsync(RelayRig.CallFrame("3"));
        var third = await rig.NextAsync();

        await Assert.That(third.ToolText).Contains($"its log, {Log}, says which and why");
        Match(third.ToolText, nameof(RelayErrors.RootRefused), RelayErrors.RootRefused("browser_navigate", null, Log));
    }

    /// <summary>
    /// An end that the background's own version wrote and cannot read is a bug, because a relay and
    /// its background are one binary. It is answered at once, as a crash is, and so is every call held
    /// before it.
    /// </summary>
    [Test]
    public async Task AnEndItsOwnVersionCannotReadIsABugAnsweredAtOnce()
    {
        await using var rig = RelayRig.Start();
        rig.Finder.Absence = new BackgroundAbsence.Starting();

        _ = await rig.InitializeAsync();
        _ = await rig.ListAsync();
        await rig.SettledAsync();

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        var at = new DateTimeOffset(2026, 10, 10, 14, 5, 0, TimeSpan.Zero);
        const string Log = @"C:\Data\BrowserAI-relay-tests\logs\browserai-20261010.log";
        rig.Finder.Absence = new BackgroundAbsence.UnreadableEnd(RelayRig.Facts.Build, ThisBuild: true, at, Log);

        await rig.SendAsync(RelayRig.CallFrame("2"));

        var first = await rig.NextAsync();
        var second = await rig.NextAsync();

        await Assert.That(first.IdText).IsEqualTo("1");
        await Assert.That(second.IdText).IsEqualTo("2");
        await Assert.That(first.IsToolError).IsTrue();
        await Assert.That(first.ToolText).IsEqualTo(
            "BrowserAI's background process ended at 2026-10-10T14:05:00.0000000+00:00 and recorded a way of ending that its own version, 9.9.9-relay-tests, cannot read, which is a bug in BrowserAI. Nothing was run. "
            + @"The person at this computer needs to read C:\Data\BrowserAI-relay-tests\logs\browserai-20261010.log, report the bug at https://github.com/SixFive7/BrowserAI/issues, and then start BrowserAI from the Start Menu. "
            + "Only that person can restart it: do not start BrowserAI yourself, and do not retry this call until they have.");

        Match(second.ToolText, nameof(RelayErrors.UnreadableEnd), RelayErrors.UnreadableEnd(at, RelayRig.Facts.Build, Log));
    }

    /// <summary>
    /// An end another version wrote is held, as a clean end is, and at the deadline answered with that
    /// version's name. Only an update or a downgrade leaves one, and the background starts again by
    /// itself after either.
    /// </summary>
    [Test]
    public async Task AnEndAnotherVersionWroteIsHeldAndNamedByThatVersionAtTheDeadline()
    {
        await using var rig = RelayRig.Start();
        const string Log = @"C:\Data\BrowserAI-relay-tests\logs\browserai-20261010.log";
        rig.Finder.Absence = new BackgroundAbsence.UnreadableEnd("9.9.10-a-later-build", ThisBuild: false, new DateTimeOffset(2026, 10, 10, 14, 5, 0, TimeSpan.Zero), Log);

        _ = await rig.InitializeAsync(KnownClients.Codex);
        _ = await rig.ListAsync();
        await rig.SettledAsync();

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        await rig.StepAsync(RelayConstants.HoldBound - OneTick);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        await rig.StepAsync(OneTick);
        var answered = await rig.NextAsync();

        await Assert.That(answered.IdText).IsEqualTo("1");
        await Assert.That(answered.IsToolError).IsTrue();
        await Assert.That(answered.ToolText).IsEqualTo(
            "BrowserAI's background was ended by version 9.9.10-a-later-build, which this version cannot read. "
            + @"If it does not come back, check its log at C:\Data\BrowserAI-relay-tests\logs\browserai-20261010.log. "
            + "No background process answered in the 45 seconds this call was held, so 'browser_navigate' was NOT run: nothing reached a browser.");
        await Assert.That(answered.ToolText).DoesNotContain(RelayErrors.IssuesUrl);

        Match(answered.ToolText, nameof(RelayErrors.EndedByAnotherVersion), RelayErrors.EndedByAnotherVersion("browser_navigate", "9.9.10-a-later-build", Log, RelayConstants.HoldBound));
    }

    /// <summary>
    /// A held call is answered at its deadline when the test's step toward it comes while the relay is
    /// arming its hold timer.
    /// </summary>
    /// <remarks>
    /// The relay reads the clock to work out the delay, and the rig's timer reads it again to add that
    /// delay. A step between the two readings makes the timer come due a whole step past the deadline,
    /// so the rig may not move the clock at that point. Here the step is taken at the relay's first
    /// reading after the finder answers, which is the hold timer's.
    /// </remarks>
    [Test]
    public async Task AHeldCallIsAnsweredAtItsDeadlineWhenAStepMeetsTheRelayArmingItsHoldTimer()
    {
        await using var rig = RelayRig.Start();
        const string Log = @"C:\Data\BrowserAI-relay-tests\logs\browserai-20261010.log";
        rig.Finder.Absence = new BackgroundAbsence.UnreadableEnd("9.9.10-a-later-build", ThisBuild: false, new DateTimeOffset(2026, 10, 10, 14, 5, 0, TimeSpan.Zero), Log);

        _ = await rig.InitializeAsync(KnownClients.Codex);
        _ = await rig.ListAsync();
        await rig.SettledAsync();

        // The finder's answer to the question the call asks is held, so the relay arms its hold timer
        // again only once the test lets that answer go.
        rig.Finder.HoldExplanations();
        await rig.SendAsync(RelayRig.CallFrame("1"));
        await rig.Finder.ExplanationWaiting.WaitAsync(TestDefaults.InProcessHang);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        // The forced order: the step to a tick short of the deadline is taken at the relay's next
        // reading of the clock, after that reading and before the timer's own.
        var stepped = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Clock.AtTheNextReading(() => stepped.SetResult(rig.StepAsync(RelayConstants.HoldBound - OneTick)));
        rig.Finder.ReleaseExplanations();

        var step = await stepped.Task.WaitAsync(TestDefaults.InProcessHang);
        await step;

        await Assert.That(rig.Clock.GetUtcNow()).IsEqualTo(DateTimeOffset.UnixEpoch + RelayConstants.HoldBound - OneTick);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        await rig.StepAsync(OneTick);
        var answered = await rig.BarrierAsync();

        await Assert.That(answered.Count).IsEqualTo(1).Because($"nothing answered the held call at its deadline. The engine held: {rig.EngineState()}");
        await Assert.That(answered[0].IdText).IsEqualTo("1");
        Match(answered[0].ToolText, nameof(RelayErrors.EndedByAnotherVersion), RelayErrors.EndedByAnotherVersion("browser_navigate", "9.9.10-a-later-build", Log, RelayConstants.HoldBound));
    }

    /// <summary>
    /// A PC's clock that is set back while a call is held holds nothing up: the relay goes on looking
    /// at its own pace, and the call is passed on to the background that has come up.
    /// </summary>
    /// <remarks>
    /// Windows corrects the clock in the first minutes after a start, when calls are held for the
    /// background. A relay that read its next look off that clock would stop looking for as long as
    /// the clock went back.
    /// </remarks>
    [Test]
    public async Task AClockSetBackWhileACallIsHeldKeepsTheRelayLooking()
    {
        await using var rig = RelayRig.Start();
        rig.Finder.Absence = new BackgroundAbsence.Starting();

        _ = await rig.InitializeAsync(KnownClients.ClaudeCode, "2.1.290");
        _ = await rig.ListAsync();
        await rig.SettledAsync();

        var held = RelayRig.CallFrame("1");
        await rig.SendAsync(held);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        rig.Clock.SetTheWallClock(TimeSpan.FromHours(-1));

        var background = rig.Finder.Offer();
        var looks = rig.Finder.Looks;
        await rig.StepAsync(RelayConstants.LookWhileHolding);

        await Assert.That(rig.Finder.Looks).IsGreaterThan(looks).Because($"the relay stopped looking. The engine held: {rig.EngineState()}");

        var hello = await background.NextAsync();
        await background.SendAsync(Frames.HelloAnswer(hello.IdText!, FakeBackground.Pid));

        var replay = await background.NextAsync();
        await background.SendAsync(Frames.ReplayAnswer(replay.IdText!));

        await Assert.That((await background.NextAsync()).Method).IsEqualTo("notifications/initialized");
        // One look, and not the hour the clock went back.
        await PassedOnAfterWaitingAsync(rig, background, held, RelayConstants.LookWhileHolding);
    }

    /// <summary>
    /// A held call no background comes for is answered once it has been held for the hold bound,
    /// whatever the PC's clock was set to meanwhile, and not a tick before.
    /// </summary>
    [Test]
    public async Task AClockSetBackMovesNoHeldCallsDeadline()
    {
        await using var rig = RelayRig.Start();
        rig.Finder.Absence = new BackgroundAbsence.Starting();

        _ = await rig.InitializeAsync(KnownClients.ClaudeCode, "2.1.290");
        _ = await rig.ListAsync();
        await rig.SettledAsync();

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        rig.Clock.SetTheWallClock(TimeSpan.FromHours(-1));

        await rig.StepAsync(RelayConstants.HoldBound - OneTick);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        await rig.StepAsync(OneTick);
        var answered = await rig.BarrierAsync();

        await Assert.That(answered.Count).IsEqualTo(1).Because($"nothing answered the held call at its deadline. The engine held: {rig.EngineState()}");
        await Assert.That(answered[0].IdText).IsEqualTo("1");
        await Assert.That(answered[0].IsToolError).IsTrue();
    }

    /// <summary>
    /// A build that is not installed is answered at once, with the command a developer runs, because
    /// nothing will ever start a background for it.
    /// </summary>
    [Test]
    public async Task ABuildThatIsNotInstalledIsAnsweredAtOnce()
    {
        await using var rig = RelayRig.Start();
        const string Executable = @"C:\Source\BrowserAI\src\BrowserAI\bin\Debug\BrowserAI.exe";
        rig.Finder.Absence = new BackgroundAbsence.NotInstalled(Executable, RelayRig.Facts.DataRoot);

        _ = await rig.InitializeAsync();
        _ = await rig.ListAsync();

        await rig.SendAsync(RelayRig.CallFrame("1"));
        var answered = await rig.NextAsync();

        await Assert.That(answered.IdText).IsEqualTo("1");
        await Assert.That(answered.ToolText).Contains($"\"{Executable}\" --background --data-root \"{RelayRig.Facts.DataRoot}\"");
        Match(answered.ToolText, nameof(RelayErrors.NotInstalled), RelayErrors.NotInstalled("browser_navigate", Executable, RelayRig.Facts.DataRoot));
    }

    /// <summary>
    /// A pipe that another Windows account has is answered at once, with whose it is and what the person can
    /// do. Without a name the relay may itself be the one with too few rights, and the answer says both.
    /// </summary>
    [Test]
    public async Task AnotherAccountsPipeIsAnsweredAtOnceWithWhoseItIs()
    {
        const string Tool = "browser_navigate";

        var named = new OtherAccount(@"PC\bob", 4321);
        var unnamed = new OtherAccount(null);

        var bob = await answeredAtOnceAsync(RelayRig.Facts, named);

        Match(bob, nameof(RelayErrors.PipeNotOurs), RelayErrors.PipeNotOurs(Tool, named));
        await Assert.That(bob).IsEqualTo(
            @"Another Windows account on this PC, 'PC\bob' (pid 4321), has taken the name of the pipe BrowserAI's background answers on, so nothing was sent to it and no background of yours can start. "
            + "'browser_navigate' was NOT run: nothing reached a browser, and waiting cannot help while this is so. "
            + @"The person at this computer needs to end that program of 'PC\bob', which restarting the computer does too, and then start BrowserAI from the Start Menu. "
            + "Only that person can do this: do not start BrowserAI yourself, and do not retry this call until they have.");

        var somebody = await answeredAtOnceAsync(RelayRig.Facts, unnamed);

        Match(somebody, nameof(RelayErrors.PipeNotOurs), RelayErrors.PipeNotOurs(Tool, unnamed));
        await Assert.That(somebody).Contains("or this BrowserAI was started with fewer rights than you have");

        // A build that is not installed has no Start Menu entry of its own.
        var developers = await answeredAtOnceAsync(RelayRig.NotInstalledFacts, named);

        await Assert.That(developers).Contains(RelayRig.NotInstalledFacts.DeveloperStart!);
        await Assert.That(developers).DoesNotContain("Start Menu");

        // A local function, so each case has a rig of its own and disposes it. The clock never moves, so an answer
        // here was not held.
        static async Task<string> answeredAtOnceAsync(RelayFacts facts, OtherAccount other)
        {
            await using var rig = RelayRig.Start(facts: facts);
            rig.Finder.Absence = new BackgroundAbsence.PipeNotOurs(other);

            _ = await rig.InitializeAsync();
            _ = await rig.ListAsync();

            await rig.SendAsync(RelayRig.CallFrame("1"));

            var answered = await rig.NextAsync();

            await Assert.That(answered.IdText).IsEqualTo("1");
            await Assert.That(answered.IsToolError).IsTrue();

            return answered.ToolText;
        }
    }

    /// <summary>
    /// A build that is not installed is never sent to the Start Menu, which would start the installed
    /// build. After a crash, a background with no pipe, a hang or a stop, each answer says what
    /// happened and names the command that starts this build's own background.
    /// </summary>
    [Test]
    public async Task ABuildThatIsNotInstalledIsNeverSentToTheStartMenu()
    {
        var facts = RelayRig.NotInstalledFacts;
        var start = facts.DeveloperStart!;
        var at = new DateTimeOffset(2026, 10, 10, 6, 0, 0, TimeSpan.Zero);
        const string Log = @"C:\Data\BrowserAI-relay-tests\logs\browserai-20261010.log";
        var said = new List<(string What, string Text)>();

        // A recorded crash, answered at once.
        await using (var rig = RelayRig.Start(facts: facts))
        {
            rig.Finder.Absence = new BackgroundAbsence.Crashed(at, 3, Log);

            _ = await rig.InitializeAsync();
            _ = await rig.ListAsync();

            await rig.SendAsync(RelayRig.CallFrame("1"));
            said.Add(("a recorded crash", (await rig.NextAsync()).ToolText));
        }

        // A background that never opened its pipe, at the deadline.
        await using (var rig = RelayRig.Start(facts: facts))
        {
            rig.Finder.Absence = new BackgroundAbsence.Starting(4321, DateTimeOffset.UnixEpoch - RelayConstants.HangBound);

            _ = await rig.InitializeAsync();
            _ = await rig.ListAsync();
            await rig.SettledAsync();

            await rig.SendAsync(RelayRig.CallFrame("1"));
            await Assert.That(await rig.BarrierAsync()).IsEmpty();

            await rig.StepAsync(RelayConstants.HoldBound);
            said.Add(("no pipe", (await rig.NextAsync()).ToolText));
        }

        // A crash and a clean stop under a call in flight.
        said.Add(("a crash during the call", await passedOnAsync(facts, new BackgroundAbsence.Crashed(at, 3, Log))));
        said.Add(("a stop during the call", await passedOnAsync(facts, new BackgroundAbsence.CleanEnd())));

        // A hang, under a call in flight and for the call after it.
        await using (var rig = RelayRig.Start(facts: facts))
        {
            var (background, _) = await rig.ConnectedAsync();
            _ = await rig.ListAsync();

            await rig.SendAsync(RelayRig.CallFrame("1"));
            await Assert.That((await background.NextAsync()).IdText).IsEqualTo("1");

            // The call the silence began under has the relay's own answer after 45 s, which sends nobody
            // anywhere. The hang's sentence goes to the call sent just before the hang bound.
            await rig.StepAsync(RelayConstants.HangBound - RelayConstants.ProbeInterval);
            await Assert.That((await OnlyAnswerAsync(rig, "1")).ToolText).DoesNotContain("The person at this computer");

            await rig.SendAsync(RelayRig.CallFrame("2"));
            await Assert.That((await NextAboutCallsAsync(background)).IdText).IsEqualTo("2");
            await rig.StepAsync(RelayConstants.ProbeInterval);
            said.Add(("a hang during the call", (await OnlyAnswerAsync(rig, "2")).ToolText));

            await rig.SendAsync(RelayRig.CallFrame("3"));
            said.Add(("a hang before the call", (await rig.NextAsync()).ToolText));
        }

        foreach (var (what, text) in said)
        {
            await Assert.That(text).DoesNotContain("Start Menu").Because($"{what}: {text}");
            await Assert.That(text).Contains(start).Because($"{what}: {text}");
        }

        await Assert.That(said.Count).IsEqualTo(6);

        // A local function, so each case has a rig of its own and disposes it.
        static async Task<string> passedOnAsync(RelayFacts facts, BackgroundAbsence absence)
        {
            await using var rig = RelayRig.Start(facts: facts);
            var (background, _) = await rig.ConnectedAsync();
            _ = await rig.ListAsync();

            await rig.SendAsync(RelayRig.CallFrame("1"));
            await Assert.That((await background.NextAsync()).IdText).IsEqualTo("1");

            rig.Finder.Absence = absence;
            background.GoAway();

            return (await rig.NextAsync()).ToolText;
        }
    }

    /// <summary>
    /// An update that is installing is answered at once, with the way back each client needs.
    /// </summary>
    /// <remarks>
    /// "Call again in a few seconds" helps only in a client that starts BrowserAI again by itself.
    /// DeepSeek Harness tries by itself for a while and then needs a restart, which only a person can
    /// give it.
    /// </remarks>
    [Test]
    public async Task AnInstallingUpdateIsAnsweredAtOnceInEachClientsWords()
    {
        foreach (var client in new[] { KnownClients.ClaudeCode, KnownClients.Codex, KnownClients.DeepSeekHarness, "some-client-nobody-has-met" })
        {
            await answeredAtOnceAsync(client);
        }

        static async Task answeredAtOnceAsync(string client)
        {
            await using var rig = RelayRig.Start();
            rig.Finder.Absence = new BackgroundAbsence.UpdateInstalling();

            _ = await rig.InitializeAsync(client);
            _ = await rig.ListAsync();

            await rig.SendAsync(RelayRig.CallFrame("1"));
            var answered = await rig.NextAsync();

            await Assert.That(answered.ToolText).StartsWith("BrowserAI is installing an update, so 'browser_navigate' was NOT run: nothing reached a browser.");

            // One instruction per client: calling again helps only where the client starts BrowserAI again
            // by itself.
            if (client == KnownClients.Codex)
            {
                await Assert.That(answered.ToolText).DoesNotContain("call again").Because("Codex starts BrowserAI again only in a new conversation");
            }
            else
            {
                await Assert.That(answered.ToolText).Contains(client switch
                {
                    KnownClients.ClaudeCode => "When your client runs with -p or in VS Code, call again in a few seconds",
                    KnownClients.DeepSeekHarness => "Your client tries to start BrowserAI again by itself for about two and a half minutes, so call again in a few seconds. If BrowserAI does not answer after that, the person at this computer needs to restart DeepSeek Harness.",
                    _ => "If your client starts BrowserAI again by itself, call again in a few seconds",
                });
            }

            if (client == KnownClients.DeepSeekHarness)
            {
                // A call an update ended is told when BrowserAI answers again, and not to repeat it.
                var ended = RelayErrors.UpdateInstallingDuringTheCall("browser_navigate", null, client);

                await Assert.That(ended).Contains("Your client tries to start BrowserAI again by itself for about two and a half minutes. If BrowserAI does not answer after that, the person at this computer needs to restart DeepSeek Harness.");
                await Assert.That(ended).DoesNotContain("call again");
            }

            Match(answered.ToolText, nameof(RelayErrors.UpdateInstalling), RelayErrors.UpdateInstalling("browser_navigate", null, client));
        }
    }

    /// <summary>
    /// The relay looks for the background only once it has a handshake to replay: at once after
    /// <c>initialize</c>, then at its idle pace, and faster while it holds a call.
    /// </summary>
    [Test]
    public async Task TheRelayLooksAtOnceAfterInitializeThenAtItsIdlePaceAndFasterWhileItHoldsACall()
    {
        await using var rig = RelayRig.Start();

        await rig.StepAsync(TimeSpan.FromSeconds(10));
        await Assert.That(rig.Finder.Looks).IsEqualTo(0);

        _ = await rig.InitializeAsync();
        _ = await rig.ListAsync();
        await rig.SettledAsync();
        await Assert.That(rig.Finder.Looks).IsEqualTo(1);

        await rig.StepAsync(RelayConstants.LookWhileIdle - OneTick);
        await Assert.That(rig.Finder.Looks).IsEqualTo(1);

        await rig.StepAsync(OneTick);
        await Assert.That(rig.Finder.Looks).IsEqualTo(2);

        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That(await rig.BarrierAsync()).IsEmpty();
        await rig.SettledAsync();

        await rig.StepAsync(RelayConstants.LookWhileHolding - OneTick);
        await Assert.That(rig.Finder.Looks).IsEqualTo(2);

        await rig.StepAsync(OneTick);
        await Assert.That(rig.Finder.Looks).IsEqualTo(3);

        await rig.StepAsync(RelayConstants.LookWhileHolding);
        await Assert.That(rig.Finder.Looks).IsEqualTo(4);
    }

    /// <summary>
    /// A look whose timer fires before its moment by the relay's clock is armed again: the relay looks
    /// when the moment comes, and goes on looking after it.
    /// </summary>
    /// <remarks>
    /// Most real timers fire early by that clock (<see cref="ManualClock.FireEarly"/>). A relay that
    /// does not arm the timer again never reaches a background that starts after it.
    /// </remarks>
    [Test]
    public async Task ALookWhoseTimerFiresEarlyIsArmedAgainAndTheRelayGoesOnLooking()
    {
        await using var rig = RelayRig.Start();

        _ = await rig.InitializeAsync();
        _ = await rig.ListAsync();
        await rig.SettledAsync();
        await Assert.That(rig.Finder.Looks).IsEqualTo(1);

        // A tick before the moment, the timer fires.
        await rig.StepAsync(RelayConstants.LookWhileIdle - OneTick);
        rig.Clock.FireEarly(OneTick);
        await rig.SettledAsync();
        await Assert.That(rig.Finder.Looks).IsEqualTo(1);

        // The moment comes, and the relay looks.
        await rig.StepAsync(OneTick);
        await Assert.That(rig.Finder.Looks).IsEqualTo(2).Because("a look whose timer fired early was never armed again");

        // And it goes on looking at its pace.
        await rig.StepAsync(RelayConstants.LookWhileIdle);
        await Assert.That(rig.Finder.Looks).IsEqualTo(3);
    }

    /// <summary>
    /// The greeting carries every fact the background needs about the client, and nothing it read from
    /// the environment.
    /// </summary>
    [Test]
    public async Task TheGreetingCarriesEveryFactTheBackgroundNeedsAboutTheClient()
    {
        await using var rig = RelayRig.Start();
        var (_, hello) = await rig.ConnectedAsync(KnownClients.Codex);
        var facts = hello.Params!;

        await Assert.That(hello.Method).IsEqualTo("browserai/hello");
        await Assert.That(hello.IdText).IsEqualTo(RelayWire.IdPrefix + "hello");
        await Assert.That(Json.Text(facts, "build")).IsEqualTo(RelayRig.Facts.Build);
        await Assert.That((int?)facts["relayPid"]).IsEqualTo(RelayRig.Facts.RelayPid);
        await Assert.That((int?)facts["clientPid"]).IsEqualTo(RelayRig.Facts.ClientPid);
        await Assert.That(Json.Text(facts["client"], "name")).IsEqualTo(KnownClients.Codex);
        await Assert.That(Json.Text(facts["client"], "version")).IsEqualTo("1.0");
        await Assert.That(Json.Text(facts, "reconnect")).IsEqualTo(nameof(RelayReconnect.McpReconnect));
        await Assert.That(Json.Text(facts, "folder")).IsEqualTo(RelayRig.Facts.Folder);
        await Assert.That(Json.Text(facts, "dataRoot")).IsEqualTo(RelayRig.Facts.DataRoot);
        await Assert.That(Json.Text(facts, "idleAt")).IsEqualTo(RelayRig.At(TimeSpan.FromMinutes(10)));

        // The classifier was asked about the client by the name it gave, once.
        await Assert.That(rig.Classified.Count).IsEqualTo(1);
        await Assert.That(rig.Classified[0]).IsEqualTo(KnownClients.Codex);

        // Eight members and no ninth: nothing else rides along.
        await Assert.That(facts.Count).IsEqualTo(8);
    }

    /// <summary>
    /// The greeting carries where the client keeps its conversation, and a VS Code tab's window,
    /// exactly as the classifier read them, and only the members it read.
    /// </summary>
    /// <remarks>
    /// The background reads the client's records when it draws its page, and only the relay can see the
    /// client's environment and its parent process, so these facts travel in the greeting.
    /// </remarks>
    [Test]
    public async Task TheGreetingCarriesWhereTheClientKeepsItsConversationAndItsWindow()
    {
        var read = new ClientReading(
            RelayReconnect.None,
            new ConversationFacts(@"C:\Users\someone\.claude", 134360637732277608, "aaaaaaaa-1111-4111-8111-111111111111", null, null),
            "1200-134360600000000000");

        await using var rig = RelayRig.Start(readClient: _ => read);
        var (_, hello) = await rig.ConnectedAsync(KnownClients.ClaudeCode);
        var facts = hello.Params!;

        await Assert.That(Json.Text(facts, "reconnect")).IsEqualTo(nameof(RelayReconnect.None));
        await Assert.That(Json.Text(facts, ConversationFacts.WindowMember)).IsEqualTo("1200-134360600000000000");

        var conversation = facts[ConversationFacts.Member] as JsonObject;

        await Assert.That(conversation).IsNotNull().Because(hello.Text);
        await Assert.That(ConversationFacts.From(conversation)).IsEqualTo(read.Conversation);
        await Assert.That(Json.Text(conversation, "clientStarted")).IsEqualTo("134360637732277608").Because("a FILETIME travels as text");
        await Assert.That(conversation!.Count).IsEqualTo(3).Because("a member the classifier did not read rode along");
        await Assert.That(facts.Count).IsEqualTo(10);
    }

    /// <summary>A classifier that fails leaves the greeting saying Unknown, and the relay connects all the same.</summary>
    [Test]
    public async Task AClassifierThatFailsLeavesTheGreetingSayingUnknown()
    {
        await using var rig = RelayRig.Start(readClient: Unclassifiable);
        var (background, hello) = await rig.ConnectedAsync(KnownClients.ClaudeCode);

        await Assert.That(Json.Text(hello.Params, "reconnect")).IsEqualTo(nameof(RelayReconnect.Unknown));

        _ = await rig.ListAsync();
        var call = RelayRig.CallFrame("1");
        await rig.SendAsync(call);
        await Assert.That((await background.NextAsync()).Text).IsEqualTo(call);
    }

    /// <summary>
    /// A background that refuses the greeting has the held calls answered with its own sentence, or
    /// with the update sentence when it says it is installing one. Its pipe is closed, and the relay
    /// looks again and connects to the next.
    /// </summary>
    [Test]
    public async Task ARefusedGreetingAnswersTheHeldCallsAndTheRelayLooksAgain()
    {
        await using var rig = RelayRig.Start();
        rig.Finder.Absence = new BackgroundAbsence.Starting();

        _ = await rig.InitializeAsync(KnownClients.ClaudeCode);
        _ = await rig.ListAsync();
        await rig.SettledAsync();

        // A different build.
        await rig.SendAsync(RelayRig.CallFrame("1"));
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        var first = rig.Finder.Offer();
        await rig.StepAsync(RelayConstants.LookWhileHolding);

        const string Sentence = "This BrowserAI background serves build 9.9.8, and this relay is build 9.9.9-relay-tests.";
        var hello = await first.NextAsync();
        await first.SendAsync(Frames.Refusal(hello.IdText!, Sentence, "build"));

        var refused = await rig.NextAsync();

        await Assert.That(refused.IdText).IsEqualTo("1");
        Match(refused.ToolText, nameof(RelayErrors.BackgroundRefused), RelayErrors.BackgroundRefused("browser_navigate", Sentence));
        await Assert.That(await first.ClosedAsync()).IsTrue();

        // An update installing.
        await rig.SendAsync(RelayRig.CallFrame("2"));
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        var second = rig.Finder.Offer();
        await rig.StepAsync(RelayConstants.LookWhileHolding);

        hello = await second.NextAsync();
        await second.SendAsync(Frames.Refusal(hello.IdText!, "BrowserAI is installing version 1.2.0.", "updating"));

        var updating = await rig.NextAsync();

        await Assert.That(updating.IdText).IsEqualTo("2");
        Match(updating.ToolText, nameof(RelayErrors.UpdateInstalling), RelayErrors.UpdateInstalling("browser_navigate", null, KnownClients.ClaudeCode));
        await Assert.That(await second.ClosedAsync()).IsTrue();

        // And the next one is greeted and served.
        var third = RelayRig.CallFrame("3");
        await rig.SendAsync(third);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        var accepting = rig.Finder.Offer();
        await rig.StepAsync(RelayConstants.LookWhileHolding);
        _ = await accepting.GreetAsync();

        await PassedOnAfterWaitingAsync(rig, accepting, third, RelayConstants.LookWhileHolding);
    }

    /// <summary>
    /// A background that closes a connection because no first message came in time says so in a refusal
    /// that carries no id. The relay's log names that refusal by its kind and sentence, and not as a
    /// frame it could not read, and the relay looks again and passes on what it held.
    /// </summary>
    [Test]
    public async Task ARefusalOfAConnectionThatSentNoFirstMessageIsLoggedByItsKindAndSentence()
    {
        const string Sentence = "This connection sent no complete first message in the 150 s after it opened, so the background closes it.";

        await using var rig = RelayRig.Start();
        rig.Finder.Absence = new BackgroundAbsence.Starting();

        _ = await rig.InitializeAsync(KnownClients.ClaudeCode);
        _ = await rig.ListAsync();
        await rig.SettledAsync();

        var call = RelayRig.CallFrame("1");

        await rig.SendAsync(call);
        await Assert.That(await rig.BarrierAsync()).IsEmpty();

        var slow = rig.Finder.Offer();
        await rig.StepAsync(RelayConstants.LookWhileHolding);
        _ = await slow.NextAsync();

        // The background's refusal as it writes it: a null id, the invalid request code and the kind
        // under data.refusal, and then the close.
        await slow.SendAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = null,
            ["error"] = new JsonObject
            {
                ["code"] = -32600,
                ["message"] = Sentence,
                ["data"] = new JsonObject { ["refusal"] = BrowserAI.Background.BackgroundServer.RefusedForNoFirstMessage },
            },
        }.ToJsonString());
        slow.GoAway();

        // The relay closes its end once it has read the close, and settles looking again.
        await Assert.That(await slow.ClosedAsync()).IsTrue();
        await rig.SettledAsync();

        // The relay looks again, and the next background is greeted and handed the call.
        var next = rig.Finder.Offer();
        await rig.StepAsync(RelayConstants.LookWhileHolding);
        _ = await next.GreetAsync();

        await PassedOnAfterWaitingAsync(rig, next, call, RelayConstants.LookWhileHolding * 2);

        var logged = string.Join(Environment.NewLine, rig.Logs.Select(record => record.Message));

        await Assert.That(logged).Contains(BrowserAI.Background.BackgroundServer.RefusedForNoFirstMessage).Because(logged);
        await Assert.That(logged).Contains(Sentence).Because(logged);
        await Assert.That(logged).DoesNotContain("could not be read as JSON-RPC").Because(logged);
    }

    /// <summary>
    /// A relay whose client asks nothing at that moment asks the finder as well when the pipe closes. Only a relay that
    /// was connected knows when a background crashed, and whoever asks before it writes the time of its own look.
    /// </summary>
    [Test]
    public async Task APipeThatClosesUnderNoCallHasTheFinderAskedAllTheSame()
    {
        await using var rig = RelayRig.Start();

        var (background, _) = await rig.ConnectedAsync(pid: 9191);

        background.GoAway();

        await WaitUntilAsync(() => rig.Finder.Explained.Count > 0, "an idle relay whose pipe closed asked nobody how the background ended");
        await Assert.That(rig.Finder.Explained).IsEquivalentTo(new int?[] { 9191 });
        await Assert.That(await rig.BarrierAsync()).IsEmpty();
    }

    /// <summary>
    /// A pipe that closes under a call in flight has the call answered once the finder has said how
    /// the background ended, asked with the pid the background gave.
    /// </summary>
    [Test]
    public async Task APipeThatClosesUnderACallAnswersItWithWhatTheFinderSays()
    {
        var at = new DateTimeOffset(2026, 10, 8, 14, 0, 0, TimeSpan.Zero);
        const string Log = @"C:\Data\BrowserAI-relay-tests\logs\browserai-20261008.log";

        // A crash recorded: the call may have run in part, and only the person restarts.
        await using (var rig = RelayRig.Start())
        {
            var (background, _) = await rig.ConnectedAsync(pid: 9191);
            _ = await rig.ListAsync();

            await rig.SendAsync(RelayRig.CallFrame("1"));
            await Assert.That((await background.NextAsync()).IdText).IsEqualTo("1");

            rig.Finder.Absence = new BackgroundAbsence.Crashed(at, 3, Log);
            background.GoAway();

            var answered = await rig.NextAsync();

            await Assert.That(answered.IdText).IsEqualTo("1");
            Match(answered.ToolText, nameof(RelayErrors.CrashedDuringTheCall), RelayErrors.CrashedDuringTheCall("browser_navigate", at, 3, Log));
            await Assert.That(rig.Finder.Explained).Contains(9191);

            // Not connected any more, and the crash stands: the next call is answered at once.
            await rig.SendAsync(RelayRig.CallFrame("2"));
            Match((await rig.NextAsync()).ToolText, nameof(RelayErrors.Crashed), RelayErrors.Crashed(at, 3, Log));
        }

        // A crash whose exit code nobody has: the moment is the one at which it was found gone.
        await using (var rig = RelayRig.Start())
        {
            var (background, _) = await rig.ConnectedAsync();
            _ = await rig.ListAsync();

            await rig.SendAsync(RelayRig.CallFrame("1"));
            await Assert.That((await background.NextAsync()).IdText).IsEqualTo("1");

            rig.Finder.Absence = new BackgroundAbsence.Crashed(at, null, Log);
            background.GoAway();

            var said = (await rig.NextAsync()).ToolText;

            await Assert.That(said).StartsWith("BrowserAI's background process crashed while 'browser_navigate' was running, and was found gone at ");
            await Assert.That(said).Contains($"{Log} or an earlier day's log beside it");
            await Assert.That(said).DoesNotContain("exit code");
            Match(said, nameof(RelayErrors.CrashedDuringTheCall), RelayErrors.CrashedDuringTheCall("browser_navigate", at, null, Log));
        }

        // An end this same version cannot read: a bug, said as a crash during a call is, and the next
        // call is answered at once.
        await using (var rig = RelayRig.Start())
        {
            var (background, _) = await rig.ConnectedAsync();
            _ = await rig.ListAsync();

            await rig.SendAsync(RelayRig.CallFrame("1"));
            await Assert.That((await background.NextAsync()).IdText).IsEqualTo("1");

            rig.Finder.Absence = new BackgroundAbsence.UnreadableEnd(RelayRig.Facts.Build, ThisBuild: true, at, Log);
            background.GoAway();

            var answered = await rig.NextAsync();

            await Assert.That(answered.IdText).IsEqualTo("1");
            Match(answered.ToolText, nameof(RelayErrors.UnreadableEndDuringTheCall), RelayErrors.UnreadableEndDuringTheCall("browser_navigate", at, RelayRig.Facts.Build, Log));

            await rig.SendAsync(RelayRig.CallFrame("2"));
            Match((await rig.NextAsync()).ToolText, nameof(RelayErrors.UnreadableEnd), RelayErrors.UnreadableEnd(at, RelayRig.Facts.Build, Log));
        }

        // A clean end: the call may have run in part, and the next call is held.
        await using (var rig = RelayRig.Start())
        {
            var (background, _) = await rig.ConnectedAsync();
            _ = await rig.ListAsync();

            await rig.SendAsync(RelayRig.CallFrame("1"));
            await Assert.That((await background.NextAsync()).IdText).IsEqualTo("1");

            rig.Finder.Absence = new BackgroundAbsence.CleanEnd();
            background.GoAway();

            var answered = await rig.NextAsync();

            await Assert.That(answered.IdText).IsEqualTo("1");
            Match(answered.ToolText, nameof(RelayErrors.StoppedDuringTheCall), RelayErrors.StoppedDuringTheCall("browser_navigate"));

            await rig.SendAsync(RelayRig.CallFrame("2"));
            await Assert.That(await rig.BarrierAsync()).IsEmpty();
        }
    }
}
