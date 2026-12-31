// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Xml.Linq;
using BrowserAI.Background;
using BrowserAI.Proxy;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// When the update notifications are shown, changed and removed, by the background and by the start after an update.
/// </summary>
/// <remarks>
/// Nothing reaches Windows: the product's own way to it is banned in this project's <c>BannedSymbols.txt</c>, and
/// every test uses a <see cref="RecordingSurface"/>. Each notification removes the others before it is shown,
/// because Windows does not always show a banner again when one replaces another under the same tag.
/// </remarks>
internal sealed class UpdateToastsTests
{
    /// <summary>
    /// A waiting update shows the ready notification once for each version, and then writes its countdown every second,
    /// each time with the next sequence number.
    /// </summary>
    [Test]
    public async Task HeldRaisesTheReadyToastOnceAndWritesItsCountdownEverySecond()
    {
        using var rig = new Rig();

        await rig.Toasts.HeldAsync("1.2.0");

        await Assert.That(rig.Surface.Lines()).IsEqualTo(Lines(
            "remove installing",
            "remove installed",
            "remove failed",
            "show ready seq=1 banner=yes reboot=yes status='Installs in 50:00 if nothing uses it' title='1 window'"));
        await Assert.That(rig.Surface.Shown.Single().Xml).Contains("BrowserAI 1.2.0 is ready to install");
        await Assert.That(rig.Toasts.Counting).IsTrue();

        // Once for each version: a second call changes nothing.
        await rig.Toasts.HeldAsync("1.2.0");
        rig.Surface.Clear();

        rig.Clock.Advance(UpdateToasts.Tick);
        rig.Clock.Advance(UpdateToasts.Tick);

        await Assert.That(rig.Surface.Lines()).IsEqualTo(Lines(
            "update ready seq=2 status='Installs in 49:59 if nothing uses it' title='1 window'",
            "update ready seq=3 status='Installs in 49:58 if nothing uses it' title='1 window'"));
    }

    /// <summary>
    /// A PC that moves to another time zone shows the time of the install in the new one from the next second on.
    /// </summary>
    /// <remarks><c>SessionTimeZoneTests</c> checks that the zone is read from Windows each time.</remarks>
    [Test]
    public async Task TheHourOnTheReadyToastFollowsThePcToAnotherTimeZone()
    {
        using var rig = new Rig();

        await rig.Toasts.HeldAsync("1.2.0");

        await Assert.That(rig.Surface.Shown.Single().Data![UpdateToastContent.WhenField]).IsEqualTo("at 00:50");

        rig.Zone = TimeZoneInfo.CreateCustomTimeZone("nine hours ahead", TimeSpan.FromHours(9), null, null);
        rig.Clock.Advance(UpdateToasts.Tick);

        await Assert.That(rig.Surface.LastWritten![UpdateToastContent.WhenField]).IsEqualTo("at 09:50")
            .Because("the PC is nine hours ahead of where the toast was raised");
    }

    /// <summary>
    /// The names of the conversations are read once, when the notification is shown, and never by its countdown.
    /// </summary>
    /// <remarks>
    /// Reading a name reads the app's own files. The countdown shows no name and can run for hours, so it would do that
    /// every second for nothing.
    /// </remarks>
    [Test]
    public async Task TheRaiseNamesTheConversationsAndTheCountdownReadsNoName()
    {
        using var rig = new Rig();

        await rig.Toasts.HeldAsync("1.2.0");

        await Assert.That(rig.Holds.NamedReads).IsEqualTo(1);
        await Assert.That(rig.Holds.CountdownReads).IsEqualTo(0);

        for (var second = 0; second < 3; second++)
        {
            rig.Clock.Advance(UpdateToasts.Tick);
        }

        await Assert.That(rig.Holds.CountdownReads).IsEqualTo(3);
        await Assert.That(rig.Holds.NamedReads).IsEqualTo(1).Because("a second of the countdown read every client's records");
    }

    /// <summary>
    /// Once Windows says that the ready notification is gone, as after a click, nothing more is written to it.
    /// </summary>
    [Test]
    public async Task TheCountdownStopsOnceWindowsNoLongerHasTheToast()
    {
        using var rig = new Rig();

        rig.Surface.Answer = sequence => sequence >= 3 ? ToastUpdateResult.NotificationNotFound : ToastUpdateResult.Succeeded;
        await rig.Toasts.HeldAsync("1.2.0");
        rig.Surface.Clear();

        for (var second = 0; second < 5; second++)
        {
            rig.Clock.Advance(UpdateToasts.Tick);
        }

        await Assert.That(rig.Surface.Lines().Split('\n').Length).IsEqualTo(2);
        await Assert.That(rig.Toasts.Counting).IsFalse();
        await Assert.That(rig.Logs.Logged("The ready toast for 1.2.0 is gone, so its countdown stopped.")).IsTrue();
    }

    /// <summary>
    /// The installing, installed and failed notifications each remove the others first and stop the countdown.
    /// </summary>
    /// <remarks>
    /// The installing one has no banner, because it follows the ready one and the installed one comes seconds later.
    /// </remarks>
    [Test]
    public async Task InstallingInstalledAndFailedRemoveTheOthersFirstAndStopTheCountdown()
    {
        using var rig = new Rig();

        await rig.Toasts.HeldAsync("1.2.0");
        rig.Surface.Clear();
        await rig.Toasts.InstallingAsync("1.2.0");

        await Assert.That(rig.Surface.Lines()).IsEqualTo(Lines("remove ready", "remove installed", "remove failed", "show installing seq=0 banner=no reboot=yes"));
        await Assert.That(rig.Surface.Shown[^1].Xml).Contains("Installing BrowserAI 1.2.0 now");
        await Assert.That(rig.Toasts.Counting).IsFalse();

        rig.Surface.Clear();
        rig.Clock.Advance(UpdateToasts.Tick);

        await Assert.That(rig.Surface.Lines()).IsEmpty();

        // The start after an update is another process, without a countdown of its own.
        using var after = new Rig(holds: false);

        await after.Memory.WaitedAsync("1.2.0");
        await after.Toasts.InstalledAsync("1.2.0");

        await Assert.That(after.Surface.Lines()).IsEqualTo(Lines("remove ready", "remove installing", "remove failed", "show installed seq=0 banner=yes reboot=no"));
        await Assert.That(await after.Memory.WaitedForAsync()).IsNull();

        after.Surface.Clear();
        await after.Memory.WaitedAsync("1.2.0");
        await after.Toasts.FailedAsync("1.2.0");

        await Assert.That(after.Surface.Lines()).IsEqualTo(Lines("remove ready", "remove installing", "remove installed", "show failed seq=0 banner=yes reboot=no"));
        await Assert.That(after.Surface.Shown[^1].Xml).Contains("BrowserAI 1.1.0 is still installed.");
        await Assert.That(after.Surface.Shown[^1].Xml).Contains(@"%LocalAppData%\velopack, and BrowserAI&apos;s in C:\data\logs.");
        await Assert.That(await after.Memory.WaitedForAsync()).IsNull();

        // A process that has no waiting update shows no ready notification.
        await after.Toasts.HeldAsync("1.3.0");

        await Assert.That(after.Surface.Shown.Count(toast => toast.Xml.Contains("ready to install", StringComparison.Ordinal))).IsEqualTo(0);
    }

    /// <summary>
    /// A ready notification whose reading of the conversations' names took longer than the update itself is not shown
    /// over the failed one.
    /// </summary>
    [Test]
    public async Task AReadyToastThatComesTooLateDoesNotTakeThePlaceOfTheFailedOne()
    {
        using var rig = new Rig();
        var names = new TaskCompletionSource();

        rig.Holds.NamedReadWaitsFor = names.Task;

        var held = rig.Toasts.HeldAsync("1.2.0");

        await rig.Toasts.InstallingAsync("1.2.0");
        await rig.Toasts.FailedAsync("1.2.0");
        names.SetResult();
        await held;

        await Assert.That(rig.Surface.Lines().Split('\n')[^1]).IsEqualTo("show failed seq=0 banner=yes reboot=no");
        await Assert.That(rig.Toasts.Counting).IsFalse();

        // Nor for a version that is no longer waiting when it was read.
        using var gone = new Rig();

        gone.Holds.Snapshot = UpdateHoldSnapshot.Nothing(gone.Clock.GetUtcNow());
        await gone.Toasts.HeldAsync("1.2.0");

        await Assert.That(gone.Surface.Lines()).IsEmpty();
    }

    /// <summary>
    /// A ready notification whose reading of the names took so long that a newer version is ready by then does not take
    /// the place of that one's.
    /// </summary>
    [Test]
    public async Task AReadyToastThatComesTooLateDoesNotTakeThePlaceOfANewerVersions()
    {
        using var rig = new Rig();
        var names = new TaskCompletionSource();

        rig.Holds.NamedReadWaitsFor = names.Task;

        var older = rig.Toasts.HeldAsync("1.2.0");

        rig.Holds.Snapshot = rig.Holds.Snapshot with { Version = "1.3.0" };
        rig.Holds.NamedReadWaitsFor = Task.CompletedTask;
        await rig.Toasts.HeldAsync("1.3.0");
        names.SetResult();
        await older;

        await Assert.That(rig.Surface.Shown.Count).IsEqualTo(1).Because("the older version's notification was shown over the newer one's");
        await Assert.That(rig.Surface.Shown[0].Xml).Contains("BrowserAI 1.3.0 is ready to install");

        rig.Surface.Clear();
        rig.Clock.Advance(TimeSpan.FromSeconds(1));

        await Assert.That(rig.Surface.Lines()).StartsWith("update ready seq=2 ");
        await Assert.That(rig.Toasts.Counting).IsTrue();
    }

    /// <summary>
    /// A request for the older version that comes only after the newer one's shows nothing, and does not keep the newer
    /// one's from being shown.
    /// </summary>
    [Test]
    public async Task ALateRequestForAnOlderVersionDoesNotCostTheNewerOneItsToast()
    {
        using var rig = new Rig();
        var names = new TaskCompletionSource();

        rig.Holds.Snapshot = rig.Holds.Snapshot with { Version = "1.3.0" };
        rig.Holds.NamedReadWaitsFor = names.Task;

        var newer = rig.Toasts.HeldAsync("1.3.0");

        rig.Holds.NamedReadWaitsFor = Task.CompletedTask;
        await rig.Toasts.HeldAsync("1.2.0");

        await Assert.That(rig.Surface.Lines()).IsEmpty();

        names.SetResult();
        await newer;

        await Assert.That(rig.Surface.Shown.Count).IsEqualTo(1).Because("the newer version's notification was never shown");
        await Assert.That(rig.Surface.Shown[0].Xml).Contains("BrowserAI 1.3.0 is ready to install");
        await Assert.That(rig.Toasts.Counting).IsTrue();
    }

    /// <summary>
    /// While Windows does not answer a second of the countdown, the seconds after it are left out and do not wait
    /// behind it. The countdown goes on once it has answered.
    /// </summary>
    [Test]
    public async Task SecondsOfTheCountdownDoNotPileUpWhileWindowsDoesNotAnswer()
    {
        using var rig = new Rig();

        await rig.Toasts.HeldAsync("1.2.0");
        rig.Surface.Clear();

        var answers = new TaskCompletionSource<ToastUpdateResult>();
        rig.Surface.SlowAnswer = answers.Task;

        for (var second = 0; second < 5; second++)
        {
            rig.Clock.Advance(UpdateToasts.Tick);
        }

        await Assert.That(rig.Surface.Lines().Split('\n').Length).IsEqualTo(1);

        rig.Surface.SlowAnswer = null;
        answers.SetResult(ToastUpdateResult.Succeeded);

        // None of the four seconds that were left out is written after the answer, and the next one is.
        await Task.Delay(TimeSpan.FromMilliseconds(100));
        await Assert.That(rig.Surface.Lines().Split('\n').Length).IsEqualTo(1);

        await WaitUntilAsync(
            () =>
            {
                rig.Clock.Advance(UpdateToasts.Tick);
                return rig.Surface.Lines().Split('\n').Length > 1;
            },
            "the countdown did not go on once Windows answered");

        await Assert.That(rig.Surface.Lines().Split('\n')[1]).StartsWith("update ready seq=3 ");
    }

    /// <summary>
    /// An update that installs at once shows nothing before the installed notification. One that has to wait shows the
    /// ready one, and then the installing one in its place without a banner.
    /// </summary>
    /// <remarks>
    /// Otherwise an update that never waited would give three banners within seconds. The background's own update core
    /// shows them here, on the clock of <see cref="BackgroundUpdateRig"/>.
    /// </remarks>
    [Test]
    public async Task AnUpdateThatInstallsAtOnceRaisesNoToastBeforeTheInstalledOneAndOneThatWaitsRaisesTheReadyOne()
    {
        // Nothing keeps it waiting, with one conversation that agrees and with none: it installs at once.
        foreach (var withRelay in new[] { true, false })
        {
            using var background = new BackgroundUpdateRig();
            using var shown = new CoreToasts(background);

            if (withRelay)
            {
                background.Relays.Connect(RelayIdleAt(background.Clock.GetUtcNow() - TimeSpan.FromMinutes(1)));
                background.Relays.Answer = _ => Agrees(background);
            }

            background.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");
            await shown.StartAsync();

            await Assert.That(background.IndexOf("apply 1.2.0 with [--after-update 1.2.0]")).IsGreaterThanOrEqualTo(0).Because(string.Join(" | ", background.Events));
            await Assert.That(shown.Surface.Lines()).IsEmpty().Because(withRelay
                ? "an update its one relay agreed to raised a toast before the installed one"
                : "an update with no relay to ask raised a toast before the installed one");
        }

        // The countdown of a conversation keeps it waiting: the ready notification, with a banner.
        using var waits = new BackgroundUpdateRig();
        using var raised = new CoreToasts(waits);
        var idleAt = waits.Clock.GetUtcNow() + TimeSpan.FromMinutes(4);

        waits.Relays.Connect(RelayIdleAt(idleAt));
        waits.Relays.Answer = _ => Agrees(waits);
        waits.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");
        await raised.StartAsync();

        await Assert.That(waits.EventsStartingWith("apply")).IsEmpty().Because("the relay's countdown runs");
        await Assert.That(raised.Surface.Lines().Split('\n')[^1]).StartsWith("show ready seq=1 banner=yes reboot=yes");

        // The countdown runs out and the conversation agrees: the installing one, without a banner.
        raised.Surface.Clear();
        waits.Clock.Advance(idleAt - waits.Clock.GetUtcNow());

        await Assert.That(waits.IndexOf("apply 1.2.0 with [--after-update 1.2.0]")).IsGreaterThanOrEqualTo(0).Because(string.Join(" | ", waits.Events));
        await Assert.That(string.Join('\n', raised.Surface.Lines().Split('\n')[^4..]))
            .IsEqualTo(Lines("remove ready", "remove installed", "remove failed", "show installing seq=0 banner=no reboot=yes"));
        await Assert.That(raised.Surface.Shown.Count(toast => !toast.SuppressPopup)).IsEqualTo(1).Because("the ready toast is the one banner the background puts up");
    }

    /// <summary>
    /// The installed notification says what the apps that the update disconnected need, and has no such line when none
    /// needs anything.
    /// </summary>
    /// <remarks>
    /// An update that installs at once shows no ready notification, so the background leaves what each app needs for the
    /// start after the update. Both use one memory here. Claude Code in VS Code starts BrowserAI again by itself.
    /// </remarks>
    [Test]
    public async Task TheInstalledToastSaysWhatTheEndedRelaysAppsNeedAndCarriesNoLineWhenNoneNeedsOne()
    {
        const string Line = "After the update: run /mcp, BrowserAI, Reconnect in 1 Claude Code terminal; 1 Codex conversation needs a new one.";

        // A terminal, a Codex conversation and Claude Code in VS Code, all quiet and agreeing.
        var (texts, remembered) = await InstalledAfterAsync(
            ("a", KnownClients.ClaudeCode, RelayReconnect.McpReconnect),
            ("b", KnownClients.Codex, RelayReconnect.Unknown),
            ("c", KnownClients.ClaudeCode, RelayReconnect.None));

        await Assert.That(Joined(texts)).IsEqualTo(Joined(["BrowserAI 1.2.0 is installed", Line]));
        await Assert.That(remembered).IsNull().Because("the after-update start left what the relays needed on disk for a later start");

        // Only Claude Code in VS Code: nothing to reconnect.
        var (vsCode, _) = await InstalledAfterAsync(("c", KnownClients.ClaudeCode, RelayReconnect.None));

        await Assert.That(Joined(vsCode)).IsEqualTo(Joined(["BrowserAI 1.2.0 is installed"]));

        // Nothing was connected.
        var (none, _) = await InstalledAfterAsync();

        await Assert.That(Joined(none)).IsEqualTo(Joined(["BrowserAI 1.2.0 is installed"]));
    }

    /// <summary>
    /// A version for which the user chose Wait for inactivity is shown again without a banner. Any other version has
    /// one.
    /// </summary>
    [Test]
    public async Task AVersionThePersonChoseToWaitForIsRaisedAgainWithNoBanner()
    {
        using var waited = new Rig();

        await waited.Memory.WaitedAsync("1.2.0");
        await waited.Toasts.HeldAsync("1.2.0");

        await Assert.That(waited.Surface.Lines().Split('\n')[^1]).StartsWith("show ready seq=1 banner=no reboot=yes");

        using var other = new Rig();

        await other.Memory.WaitedAsync("1.1.9");
        await other.Toasts.HeldAsync("1.2.0");

        await Assert.That(other.Surface.Lines().Split('\n')[^1]).StartsWith("show ready seq=1 banner=yes reboot=yes");
    }

    /// <summary>
    /// An update that no longer waits takes its ready notification with it. One that is installing writes nothing more,
    /// because the installing notification comes in its place. When it goes back to waiting instead, the notification
    /// that is still there counts on.
    /// </summary>
    [Test]
    public async Task AnUpdateThatStopsWaitingTakesItsCountdownWithIt()
    {
        using var rig = new Rig();

        await rig.Toasts.HeldAsync("1.2.0");
        rig.Surface.Clear();
        rig.Holds.Snapshot = UpdateHoldSnapshot.Nothing(rig.Clock.GetUtcNow());
        rig.Clock.Advance(UpdateToasts.Tick);

        await Assert.That(rig.Surface.Lines()).IsEqualTo(Lines("remove ready"));
        await Assert.That(rig.Toasts.Counting).IsFalse();

        using var installing = new Rig();

        await installing.Toasts.HeldAsync("1.2.0");
        installing.Surface.Clear();
        installing.Holds.Snapshot = installing.Holds.Snapshot with { State = UpdateHoldState.Installing };
        installing.Clock.Advance(UpdateToasts.Tick);

        await Assert.That(installing.Surface.Lines()).IsEmpty();

        installing.Holds.Snapshot = installing.Holds.Snapshot with { State = UpdateHoldState.Held };
        installing.Clock.Advance(UpdateToasts.Tick);

        await Assert.That(installing.Surface.Lines()).StartsWith("update ready seq=2");
    }

    /// <summary>What Windows refuses is logged, and nothing is thrown into the background.</summary>
    [Test]
    public async Task WhatWindowsRefusesIsALogRecordAndNothingThrows()
    {
        using var rig = new Rig();

        rig.Surface.ShowThrows = true;
        await rig.Toasts.HeldAsync("1.2.0");

        await Assert.That(rig.Toasts.Counting).IsFalse();
        await Assert.That(rig.Logs.Logged("Windows did not show the update toast 'ready'.")).IsTrue();

        using var updates = new Rig();

        await updates.Toasts.HeldAsync("1.2.0");
        updates.Surface.UpdateThrows = true;
        updates.Clock.Advance(UpdateToasts.Tick);
        updates.Surface.UpdateThrows = false;
        updates.Clock.Advance(UpdateToasts.Tick);

        await Assert.That(updates.Logs.Logged("A second of the ready toast's countdown failed.")).IsTrue();
        await Assert.That(updates.Toasts.Counting).IsTrue();
        await Assert.That(updates.Surface.Lines().Split('\n')[^1]).StartsWith("update ready seq=3 ");
    }

    /// <summary>
    /// A toast that Windows does not remove is a log record, and the toast that takes its place is shown
    /// all the same: the person still hears that the update is in.
    /// </summary>
    [Test]
    public async Task AToastWindowsDoesNotRemoveKeepsNoOtherToastBack()
    {
        using var rig = new Rig();

        await rig.Toasts.HeldAsync("1.2.0");

        rig.Surface.Clear();
        rig.Surface.RemoveThrows = true;

        await rig.Toasts.InstalledAsync("1.2.0");

        await Assert.That(rig.Surface.Lines()).StartsWith($"show {UpdateToastContent.InstalledTag} ");

        foreach (var tag in UpdateToastContent.Tags.Where(static tag => tag != UpdateToastContent.InstalledTag))
        {
            await Assert.That(rig.Logs.Logged($"Windows did not remove the update toast '{tag}'.")).IsTrue().Because(tag);
        }
    }

    /// <summary>
    /// A record between the processes that cannot be read, written or cleared costs a line of a toast and never the
    /// toast, and what holds the update that cannot be read costs the ready toast alone.
    /// </summary>
    [Test]
    public async Task ARecordThatCannotBeReadWrittenOrClearedIsALogLineAndTheToastIsShown()
    {
        var memory = new MemoryInProcess { Failure = new IOException("the record") };

        using (var rig = new Rig(memory: memory))
        {
            await rig.Toasts.HeldAsync("1.2.0");

            await Assert.That(rig.Surface.Lines()).Contains("show ready seq=1 banner=yes");
            await Assert.That(MemoryFailures(rig)).IsEqualTo(1);

            await rig.Toasts.EndingAsync("1.2.0", [RelayReconnect.McpReconnect]);

            await Assert.That(MemoryFailures(rig)).IsEqualTo(2);

            await rig.Toasts.InstalledAsync("1.2.0");

            await Assert.That(rig.Surface.Lines()).Contains("show installed ");
            await Assert.That(MemoryFailures(rig)).IsEqualTo(4).Because("what the ended relays need was not read, and the record not cleared");

            await rig.Toasts.FailedAsync("1.3.0");

            await Assert.That(rig.Surface.Lines()).Contains("show failed ");
            await Assert.That(MemoryFailures(rig)).IsEqualTo(5);
        }

        using (var rig = new Rig())
        {
            rig.Holds.Failure = new IOException("the holds");
            await rig.Toasts.HeldAsync("1.2.0");

            await Assert.That(rig.Surface.Lines()).IsEmpty();
            await Assert.That(ReadFailures(rig)).IsEqualTo(1);

            // The next time it can be read, and a second of the countdown cannot.
            rig.Holds.Failure = null;
            await rig.Toasts.HeldAsync("1.2.0");
            rig.Holds.Failure = new IOException("the holds");
            rig.Clock.Advance(UpdateToasts.Tick);

            await Assert.That(ReadFailures(rig)).IsEqualTo(2);
            await Assert.That(rig.Toasts.Counting).IsTrue();

            rig.Holds.Failure = null;
            rig.Surface.Clear();
            rig.Clock.Advance(UpdateToasts.Tick);

            await Assert.That(rig.Surface.Lines()).StartsWith("update ready seq=2 ");
        }
    }

    /// <summary>
    /// A toast is raised in one turn: what comes while Windows still answers waits, and what comes after the
    /// dispose does nothing.
    /// </summary>
    [Test]
    public async Task EachToastHasItsTurnToTheEndAndNoneComesAfterTheDispose()
    {
        using var rig = new Rig();

        rig.Surface.ShowWaits = new TaskCompletionSource();

        var installing = rig.Toasts.InstallingAsync("1.2.0");
        var installed = rig.Toasts.InstalledAsync("1.2.0");

        await Assert.That(installing.IsCompleted).IsFalse();
        await Assert.That(rig.Surface.Shown.Count).IsEqualTo(1).Because("a toast was raised while Windows still answered about another one");

        rig.Surface.ShowWaits.SetResult();
        await installing.WaitAsync(TestDefaults.InProcessHang);
        await installed.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(rig.Surface.Shown.Count).IsEqualTo(2);

        // One that has its turn when the toasts are disposed ends, and the one that waited for it does nothing.
        rig.Surface.ShowWaits = new TaskCompletionSource();

        var last = rig.Toasts.FailedAsync("1.2.0");
        rig.Toasts.Dispose();
        rig.Surface.ShowWaits.SetResult();
        await last.WaitAsync(TestDefaults.InProcessHang);

        rig.Surface.Clear();
        await rig.Toasts.HeldAsync("1.3.0");
        await rig.Toasts.InstallingAsync("1.3.0");
        await rig.Toasts.InstalledAsync("1.3.0");
        await rig.Toasts.FailedAsync("1.3.0");

        await Assert.That(rig.Surface.Lines()).IsEmpty();
        await Assert.That(rig.Surface.Shown.Count).IsEqualTo(3);
        await Assert.That(rig.Holds.NamedReads).IsEqualTo(0);
    }

    /// <summary>The user's choice to wait is one file in the data folder.</summary>
    [Test]
    public async Task ThePersonsWaitIsOneFileReadBackAndForgotten()
    {
        using var scratch = await ScratchDirectory.CreateAsync("toast-memory");

        var memory = UpdateToastMemoryFile.In(Path.Combine(scratch.Path, "data"));

        await Assert.That(await memory.WaitedForAsync()).IsNull();

        await memory.WaitedAsync("1.2.0");

        await Assert.That(await memory.WaitedForAsync()).IsEqualTo("1.2.0");
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(scratch.Path, "data", UpdateToastMemoryFile.FileName))).IsEqualTo("1.2.0");

        // What the disconnected apps need, one word each, for this version only.
        await memory.EndedAsync("1.2.0", [RelayReconnect.McpReconnect, RelayReconnect.NewConversation, RelayReconnect.None, RelayReconnect.Unknown]);

        await Assert.That(await File.ReadAllTextAsync(Path.Combine(scratch.Path, "data", UpdateToastMemoryFile.EndedFileName))).IsEqualTo("1.2.0\nmcp,new-conversation,none,unknown");
        await Assert.That(Joined(await memory.EndedForAsync("1.2.0") ?? [])).IsEqualTo(Joined([RelayReconnect.McpReconnect, RelayReconnect.NewConversation, RelayReconnect.None, RelayReconnect.Unknown]));
        await Assert.That(await memory.EndedForAsync("1.3.0")).IsNull();

        // Both go at once, because the program forgets once. It has one try, and a virus scanner can have a file that was
        // just written.
        await KeptOnRed.WaitUntilOthersLetGoAsync(Path.Combine(scratch.Path, "data"));
        await memory.ForgetAsync();

        await Assert.That(await memory.WaitedForAsync()).IsNull();
        await Assert.That(await memory.EndedForAsync("1.2.0")).IsNull();
        await Assert.That(Directory.EnumerateFiles(Path.Combine(scratch.Path, "data"))).IsEmpty();

        // Each goes when it is there alone: a person can wait for an update that ended nothing yet, and an update that nobody
        // waited for ends conversations too.
        foreach (var remember in (Func<Task>[])[() => memory.WaitedAsync("1.2.0"), () => memory.EndedAsync("1.2.0", [RelayReconnect.McpReconnect])])
        {
            await remember();

            var remembered = Path.GetFileName(Directory.EnumerateFiles(Path.Combine(scratch.Path, "data")).Single());

            await KeptOnRed.WaitUntilOthersLetGoAsync(Path.Combine(scratch.Path, "data"));
            await memory.ForgetAsync();

            await Assert.That(Directory.EnumerateFiles(Path.Combine(scratch.Path, "data"))).IsEmpty().Because(remembered);
        }

        // With nothing left to forget it is no failure.
        await memory.ForgetAsync();
    }

    /// <summary>
    /// The notifications can read what keeps the update waiting and cannot install it.
    /// </summary>
    /// <remarks>Only the update page installs. Install now on a notification opens that page.</remarks>
    [Test]
    public async Task TheToastsAreHandedWhatHoldsTheUpdateAndNothingThatInstalls()
    {
        await Assert.That(typeof(DeferredUpdateHolds).IsAssignableTo(typeof(IUpdateHolds))).IsFalse();
        await Assert.That(typeof(UpdateToasts).GetMethod(nameof(UpdateToasts.ForThisProcess))!.GetParameters()[0].ParameterType.IsAssignableTo(typeof(IUpdateHolds))).IsFalse();
    }

    private static string Lines(params string[] lines) => string.Join('\n', lines);

    private static string Joined<T>(IEnumerable<T> items) => string.Join(" | ", items);

    /// <summary>
    /// Installs 1.2.0 at once with these conversations connected, then shows the installed notification as the start
    /// after an update does.
    /// </summary>
    /// <returns>Its lines, and what the memory still has for 1.2.0.</returns>
    private static async Task<(List<string> Texts, IReadOnlyList<RelayReconnect>? Remembered)> InstalledAfterAsync(
        params (string Id, string Client, RelayReconnect Reconnect)[] relays)
    {
        var memory = new MemoryInProcess();

        using (var background = new BackgroundUpdateRig())
        using (var shown = new CoreToasts(background, memory))
        {
            foreach (var (id, client, reconnect) in relays)
            {
                background.Relays.Connect(new RelayState(id, client, "1.0.0", @"C:\project", background.Clock.GetUtcNow() - TimeSpan.FromMinutes(1), CallInFlight: false) { Reconnect = reconnect });
            }

            background.Relays.Answer = _ => Agrees(background);
            background.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");
            await shown.StartAsync();

            await Assert.That(background.IndexOf("apply 1.2.0 with [--after-update 1.2.0]")).IsGreaterThanOrEqualTo(0).Because(string.Join(" | ", background.Events));
        }

        using var after = new Rig(holds: false, memory: memory);

        await after.Toasts.InstalledAsync("1.2.0");

        var toast = XDocument.Parse(after.Surface.Shown.Single().Xml);

        return ([.. toast.Descendants("text").Select(text => text.Value)], await memory.EndedForAsync("1.2.0"));
    }

    /// <summary>How many times the record between the processes could not be used.</summary>
    private static int MemoryFailures(Rig rig) => rig.Logs.Records.Count(record => record.EventId.Id is 7109 && record.Exception is IOException);

    /// <summary>How many times what holds the update could not be read.</summary>
    private static int ReadFailures(Rig rig) => rig.Logs.Records.Count(record => record.EventId.Id is 7108 && record.Exception is IOException);

    /// <summary>A conversation without a running call, whose countdown runs out at this moment.</summary>
    private static RelayState RelayIdleAt(DateTimeOffset idleAt) =>
        new("a", KnownClients.ClaudeCode, "2.1.300", @"C:\project", idleAt, CallInFlight: false);

    /// <summary>The answer of a conversation that agrees.</summary>
    private static RelayReadiness Agrees(BackgroundUpdateRig rig) =>
        new(true, rig.Clock.GetUtcNow() - TimeSpan.FromMinutes(1), CallInFlight: false);

    /// <summary>
    /// The product's notifications over a recording surface, shown by a real update core and put together as
    /// <c>Program.Background</c> does it.
    /// </summary>
    private sealed class CoreToasts : IDisposable
    {
        private readonly BackgroundUpdateRig _rig;
        private readonly DeferredUpdateHolds _holds = new();
        private readonly UpdateToasts _toasts;

        public CoreToasts(BackgroundUpdateRig rig, MemoryInProcess? memory = null)
        {
            _rig = rig;
            _toasts = new UpdateToasts(Surface, _holds, memory ?? new MemoryInProcess(), Rig.Facts, rig.Clock, static () => TimeZoneInfo.Utc, Logs.CreateLogger("toasts"));
        }

        public RecordingSurface Surface { get; } = new();

        public CapturingLoggerProvider Logs { get; } = new();

        /// <summary>Makes the update core with these notifications and starts it.</summary>
        public async Task StartAsync()
        {
            var updates = _rig.Build(_toasts);

            _holds.Target = updates;
            await updates.StartAsync();
            _rig.Settle();
        }

        public void Dispose()
        {
            _toasts.Dispose();
            Logs.Dispose();
        }
    }

    /// <summary>One <see cref="UpdateToasts"/> with its recording surface, its waiting update and its clock.</summary>
    private sealed class Rig : IDisposable
    {
        public Rig(bool holds = true, MemoryInProcess? memory = null)
        {
            Memory = memory ?? new MemoryInProcess();

            Holds = new ScriptedHolds
            {
                // A visible window with fifty minutes to go.
                Snapshot = new UpdateHoldSnapshot(
                    Clock.GetUtcNow(),
                    UpdateHoldState.Held,
                    "1.2.0",
                    [],
                    [new HoldingSession(@"C:\work\window", null, Clock.GetUtcNow().AddMinutes(50))],
                    []),
            };

            Toasts = new UpdateToasts(Surface, holds ? Holds : null, Memory, Facts, Clock, () => Zone, Logs.CreateLogger("toasts"));
        }

        public static UpdateToastFacts Facts { get; } = new("1.1.0", @"%LocalAppData%\velopack\velopack_BrowserAI.app.log", @"C:\data\logs");

        public ManualClock Clock { get; } = new();

        public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;

        public RecordingSurface Surface { get; } = new();

        public ScriptedHolds Holds { get; }

        public MemoryInProcess Memory { get; }

        public UpdateToasts Toasts { get; }

        public CapturingLoggerProvider Logs { get; } = new();

        public void Dispose()
        {
            Toasts.Dispose();
            Logs.Dispose();
        }
    }

    /// <summary>Records what Windows would have been asked, one line for each call.</summary>
    private sealed class RecordingSurface : IToastSurface
    {
        private readonly List<string> _lines = [];

        public List<ToastRequest> Shown { get; } = [];

        public IReadOnlyDictionary<string, string>? LastWritten { get; private set; }

        public Func<uint, ToastUpdateResult> Answer { get; set; } = _ => ToastUpdateResult.Succeeded;

        public bool ShowThrows { get; set; }

        /// <summary>What Windows' answer to a shown toast waits for, if anything.</summary>
        public TaskCompletionSource? ShowWaits { get; set; }

        public bool UpdateThrows { get; set; }

        /// <summary>An answer to an update that comes only when the test gives it.</summary>
        public Task<ToastUpdateResult>? SlowAnswer { get; set; }

        public bool RemoveThrows { get; set; }

        public string Lines() => string.Join('\n', _lines);

        public void Clear() => _lines.Clear();

        public Task ShowAsync(string tag, string group, ToastRequest toast, uint sequence)
        {
            if (ShowThrows)
            {
                throw new InvalidOperationException("Windows said no.");
            }

            Shown.Add(toast);
            _lines.Add($"show {tag} seq={sequence} banner={(toast.SuppressPopup ? "no" : "yes")} reboot={(toast.ExpiresOnReboot ? "yes" : "no")}"
                + (toast.Data is { } data ? $" status='{data[UpdateToastContent.StatusField]}' title='{data[UpdateToastContent.HoldersField]}'" : string.Empty));
            return ShowWaits?.Task ?? Task.CompletedTask;
        }

        public Task<ToastUpdateResult> UpdateAsync(string tag, string group, IReadOnlyDictionary<string, string> values, uint sequence)
        {
            if (UpdateThrows)
            {
                throw new InvalidOperationException("Windows said no.");
            }

            if (SlowAnswer is { } slow)
            {
                _lines.Add($"update {tag} seq={sequence} unanswered");
                return slow;
            }

            LastWritten = values;
            _lines.Add($"update {tag} seq={sequence} status='{values[UpdateToastContent.StatusField]}' title='{values[UpdateToastContent.HoldersField]}'");
            return Task.FromResult(Answer(sequence));
        }

        public Task RemoveAsync(string tag, string group)
        {
            if (RemoveThrows)
            {
                throw new InvalidOperationException("Windows said no.");
            }

            _lines.Add($"remove {tag}");
            return Task.CompletedTask;
        }
    }

    /// <summary>What keeps the update waiting, as the test sets it.</summary>
    private sealed class ScriptedHolds : IUpdateHolds
    {
        private int _named;
        private int _countdown;

        public required UpdateHoldSnapshot Snapshot { get; set; }

        /// <summary>What a read throws, if anything.</summary>
        public Exception? Failure { get; set; }

        /// <summary>How many reads named every conversation.</summary>
        public int NamedReads => Volatile.Read(ref _named);

        /// <summary>How many reads were for a second of the countdown.</summary>
        public int CountdownReads => Volatile.Read(ref _countdown);

        /// <summary>What a read of the names waits for. It answers what held the update when it began.</summary>
        public Task NamedReadWaitsFor { get; set; } = Task.CompletedTask;

        public async Task<UpdateHoldSnapshot> ReadAsync()
        {
            _ = Interlocked.Increment(ref _named);

            var began = Failure is { } failure ? throw failure : Snapshot;

            await NamedReadWaitsFor;
            return began;
        }

        public UpdateHoldSnapshot ReadCountdown()
        {
            _ = Interlocked.Increment(ref _countdown);
            return Failure is { } failure ? throw failure : Snapshot;
        }

        public Task<string?> InstallNowAsync(string version, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    }

    /// <summary>The memory of the notifications, kept in this process.</summary>
    private sealed class MemoryInProcess : IUpdateToastMemory
    {
        private string? _version;
        private (string Version, IReadOnlyList<RelayReconnect> Needs)? _ended;

        /// <summary>What every read, write and clearing throws, if anything.</summary>
        public Exception? Failure { get; init; }

        public Task<string?> WaitedForAsync() => Failure is { } failure ? Task.FromException<string?>(failure) : Task.FromResult(_version);

        public Task WaitedAsync(string version)
        {
            _version = version;
            return Task.CompletedTask;
        }

        public Task EndedAsync(string version, IReadOnlyList<RelayReconnect> needs)
        {
            if (Failure is { } failure)
            {
                return Task.FromException(failure);
            }

            _ended = (version, [.. needs]);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<RelayReconnect>?> EndedForAsync(string version) =>
            Failure is { } failure ? Task.FromException<IReadOnlyList<RelayReconnect>?>(failure)
            : Task.FromResult(_ended is { } ended && string.Equals(ended.Version, version, StringComparison.OrdinalIgnoreCase) ? ended.Needs : null);

        public Task ForgetAsync()
        {
            if (Failure is { } failure)
            {
                return Task.FromException(failure);
            }

            _version = null;
            _ended = null;
            return Task.CompletedTask;
        }
    }
}
