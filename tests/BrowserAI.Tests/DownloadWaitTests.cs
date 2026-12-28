// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;
using BrowserAI.Proxy;
using BrowserAI.Relay;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A call that needs a browser which is still being downloaded waits for it and then runs: what
/// its caller is told meanwhile, and everything that ends the wait.
/// </summary>
/// <remarks>
/// <para>
/// <b>The maintainer's 260.15 and 260.16, 2026-12-28</b>, in his words verbatim: <i>"dowe use
/// the same 'return a unique number (guid or something else? tell me) with a async status check
/// tool' pattern everywhere? I have the feeling that the 'fail but retry to do anyway' and the
/// 'slow response ask later with number' pattern is now implemented differently on multiple
/// places. Can we get these all aligned."</i> Until then such a call was refused at once and its
/// caller was asked to make it again.
/// </para>
/// <para>
/// <b>Two clocks.</b> The 45 seconds and the hour run on the arm's own; the installer is a double
/// that ends when the arm says so, looked at every 20 milliseconds of real time.
/// </para>
/// </remarks>
internal sealed class DownloadWaitTests
{
    private const string Navigate = "browser_navigate";

    private const string Snapshot = "browser_snapshot";

    private const string Configuration = "browser_get_config";

    private const string Phone = "Pixel 7";

    private const string InstallerSaid = "the suite's mirror hung up";

    private const string TheSettingsPageSaid = "the settings page of the suite's double did not open";

    private const string RawAnswer = """{"content":[{"type":"text","text":"done"}],"isError":false}""";

    /// <summary>
    /// The call has <c>still_running</c> after 45 seconds with the shared words untouched and the
    /// download's own sentence after them, each wait for it says that sentence too, and once the
    /// browser is there it runs on the same browser server and its result is fetched.
    /// </summary>
    /// <remarks>Planted red by refusing the call at once, as it was.</remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ACallWhoseBrowserIsOnItsWayWaitsForItAndThenRuns()
    {
        await using var rig = await DownloadRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = rig.FolderOf("waits");
        var opened = await relay.RequestAsync("tools/call", Init(directory));

        await Assert.That(opened.IsToolError).IsFalse().Because(opened.Text);
        await Assert.That(opened.ToolText).Contains("browserProvisioning: provisioning");
        await Assert.That(opened.ToolText).Contains("one that is called now waits until the browser is there and then runs.");

        await SendAndWaitAsync(relay, "slow-1", directory, Navigate);

        // One tick short of the bound nothing has been said, as with every other slow call.
        rig.Clock.Advance(RelayConstants.AnswerWithin - TimeSpan.FromTicks(ManualClock.OneTick));
        await Assert.That(await FramesBeforeABarrierAsync(relay)).IsEmpty();
        rig.Clock.AdvanceTicks(ManualClock.OneTick);

        var (answer, _) = await relay.AnswerToAsync("slow-1");
        var value = ValueIn(answer);

        await saysHowFarItIsAsync(answer, seconds: 45);

        await relay.SendAsync(WaitCall("wait-1", value));
        await rig.WaitIsArmedAsync();
        rig.Clock.Advance(RelayConstants.AnswerWithin);
        await saysHowFarItIsAsync((await relay.AnswerToAsync("wait-1")).Answer, seconds: 90);

        await Assert.That(rig.Received(Navigate)).IsEqualTo(0).Because("the browser server was asked before its browser was there");
        await RowSaysAsync(directory, Navigate, SessionStore.InFlight);

        // The browser lands while the next request waits, which is answered with the result.
        await relay.SendAsync(WaitCall("wait-2", value));
        await rig.WaitIsArmedAsync();
        rig.TheBrowserLands();

        await Assert.That((await relay.AnswerToAsync("wait-2")).Answer.Text).IsEqualTo(FrameOf("wait-2", RawAnswer));
        await RowSaysAsync(directory, Navigate, SessionStore.Successful);
        await Assert.That(rig.Received(Navigate)).IsEqualTo(1);
        await Assert.That(rig.Sessions.SessionChildren.Count).IsEqualTo(1).Because("the session was opened again to get its browser");
        await Assert.That(rig.Installs.Count).IsEqualTo(1);

        async Task saysHowFarItIsAsync(WireFrame said, int seconds)
        {
            var shared = StillRunningText.Of(value, Navigate, TimeSpan.FromSeconds(seconds), directory);

            await Assert.That(said.IsToolError).IsFalse();
            await Assert.That(said.ToolText).StartsWith(shared[..^1] + ",\"waitingFor\":\"");

            var waitsFor = (string)JsonNode.Parse(said.ToolText)!["waitingFor"]!;

            await Assert.That(waitsFor).StartsWith("This call waits for the session's browser: BrowserAI is downloading chromium, and browser_navigate goes on by itself once that is there. ");
            await Assert.That(waitsFor).Contains(BrowserProvisioner.DownloadSizeFor(ProvisionedBrowsers.Chromium));
        }
    }

    /// <summary>
    /// Once the browser is there a call that is slow for a reason of its own says nothing of a
    /// download, and counts as running: its session is kept when its client goes.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ACallThatWentOnSaysNothingOfADownloadAndKeepsItsSession()
    {
        await using var rig = await DownloadRig.StartAsync();
        using var next = await rig.Background.ConnectARelayAsync();
        using var leaving = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(leaving, "goes-on");

        await SendAndWaitAsync(leaving, "slow-1", directory, Snapshot);
        await Assert.That(rig.Session(directory).HasACallRunning).IsFalse().Because("a call that only waits for a download would keep a session with no browser");

        rig.TheBrowserLands();
        await BackgroundServerRig.WaitUntilAsync(() => rig.Received(Snapshot) is 1, "the call never went on to the browser server");
        await Assert.That(rig.Session(directory).HasACallRunning).IsTrue();

        rig.Clock.Advance(RelayConstants.AnswerWithin);

        var (answer, _) = await leaving.AnswerToAsync("slow-1");
        var value = ValueIn(answer);

        await Assert.That(answer.ToolText).IsEqualTo(StillRunningText.Of(value, Snapshot, RelayConstants.AnswerWithin, directory));

        leaving.Dispose();
        await BackgroundServerRig.WaitUntilAsync(() => rig.Session(directory).IsDetached, "the session still counts as driven by a client that went");
        await Assert.That(rig.Background.Host.Sessions.HeldCount).IsEqualTo(1);

        rig.LetTheSnapshotGo();
        await Assert.That((await FetchAsync(next, "fetch", value)).Text).IsEqualTo(FrameOf("fetch", RawAnswer));
    }

    /// <summary>
    /// Every call that needs the browser waits for the same download, the second on a session and
    /// the first on another, <c>browser_get_config</c> included.
    /// </summary>
    /// <remarks>
    /// <c>browser_get_config</c> looks as if it needs no browser and does: upstream resolves the
    /// executable before it answers, measured 2026-08-16.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task EveryCallThatNeedsTheBrowserWaitsForOneDownload()
    {
        await using var rig = await DownloadRig.StartAsync();
        using var one = await rig.Background.ConnectARelayAsync();
        using var other = await rig.Background.ConnectARelayAsync();

        var first = await rig.OpenAsync(one, "first");
        var second = await rig.OpenAsync(other, "second");

        await SendAndWaitAsync(one, "one", first, Navigate);
        await SendAndWaitAsync(one, "two", first, Configuration);
        await SendAndWaitAsync(other, "three", second, Navigate);

        await Assert.That(rig.Received(Navigate) + rig.Received(Configuration)).IsEqualTo(0);

        rig.TheBrowserLands();

        var (two, before) = await one.AnswerToAsync("two");
        var answerOne = before.SingleOrDefault(static frame => frame.IdText is "one") ?? (await one.AnswerToAsync("one")).Answer;

        await Assert.That(two.Text).IsEqualTo(FrameOf("two", RawAnswer));
        await Assert.That(answerOne.Text).IsEqualTo(FrameOf("one", RawAnswer));
        await Assert.That((await other.AnswerToAsync("three")).Answer.Text).IsEqualTo(FrameOf("three", RawAnswer));
        await Assert.That(rig.Installs.Count).IsEqualTo(1);
    }

    /// <summary>
    /// A download that fails gives the call that waited the failure a call has always had, with
    /// the pause before a new try, and the next call has it at once and starts nothing.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ADownloadThatFailsGivesTheWaitingCallItsFailure()
    {
        await using var rig = await DownloadRig.StartAsync(static (directory, lands) => FakeInstaller.FailingWhenReleased(directory, InstallerSaid, lands));
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "fails");
        var notInstalled = SessionErrors.BrowserNotInstalled(Navigate, directory, "|").Split('|')[0];

        await SendAndWaitAsync(relay, "slow-1", directory, Navigate);
        rig.TheBrowserLands();

        var (failed, _) = await relay.AnswerToAsync("slow-1");

        await Assert.That(failed.IsToolError).IsTrue();
        await Assert.That(failed.ToolText).StartsWith(notInstalled);
        await Assert.That(failed.ToolText).Contains(InstallerSaid);
        await Assert.That(failed.ToolText).Contains("BrowserAI waits before it downloads again: a browser call ");
        await RowSaysAsync(directory, Navigate, SessionStore.Failed);

        var again = await relay.RequestAsync("tools/call", CallOf(directory, Navigate));

        await Assert.That(again.IsToolError).IsTrue();
        await Assert.That(again.ToolText).StartsWith(notInstalled);
        await Assert.That(rig.Installs.Count).IsEqualTo(1);
        await Assert.That(rig.Received(Navigate)).IsEqualTo(0);
    }

    /// <summary>
    /// No wait is for ever: a download that writes nothing is stopped by the cap every download
    /// has, and the call that waited for it is told.
    /// </summary>
    /// <remarks>The download's own clock is the arm's too here, moved a minute at a time.</remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ADownloadThatStandsStillEndsTheWaitAtItsOwnCap()
    {
        var downloads = new ManualClock();

        await using var rig = await DownloadRig.StartAsync(
            static (_, _) => FakeInstaller.Hanging(),
            new ProvisioningTimers { Poll = TimeSpan.FromMinutes(1), LongestLook = TimeSpan.FromHours(1), Clock = downloads });
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "stands-still");

        await SendAndWaitAsync(relay, "slow-1", directory, Navigate);

        var answering = relay.AnswerToAsync("slow-1");
        var waited = Stopwatch.StartNew();

        while (!answering.IsCompleted && waited.Elapsed < TestDefaults.InProcessHang)
        {
            downloads.Advance(TimeSpan.FromMinutes(1));
            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }

        var (ended, _) = await answering;

        await Assert.That(ended.IsToolError).IsTrue();
        await Assert.That(ended.ToolText).StartsWith(SessionErrors.BrowserNotInstalled(Navigate, directory, "|").Split('|')[0]);
        await Assert.That(ended.ToolText).Contains("wrote nothing at all under");
        await Assert.That(rig.Installs.Single().WasStopped).IsTrue();
    }

    /// <summary>
    /// The tools that need no browser answer while a call of the same session waits, and a close
    /// ends the wait with what it did and leaves the download running.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheOtherToolsDoNotWaitBehindItAndACloseEndsTheWait()
    {
        await using var rig = await DownloadRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "closed");

        await SendAndWaitAsync(relay, "slow-1", directory, Navigate);

        var listed = await relay.RequestAsync("tools/call", Tool(SessionToolSurface.List, new JsonObject { ["directory"] = rig.Sessions.Root }));
        var caughtUp = await relay.RequestAsync("tools/call", OnSession(SessionToolSurface.CatchUp, directory));
        var purpose = OnSession(SessionToolSurface.ChangePurpose, directory);

        purpose["arguments"]!["purpose"] = "what the suite says it is for now";

        var changed = await relay.RequestAsync("tools/call", purpose);

        await Assert.That(listed.IsToolError).IsFalse().Because(listed.Text);
        await Assert.That(listed.ToolText).Contains(directory);
        await Assert.That(caughtUp.IsToolError).IsFalse().Because(caughtUp.Text);
        await Assert.That(caughtUp.ToolText).Contains(Navigate);
        await Assert.That(changed.IsToolError).IsFalse().Because(changed.Text);
        await RowSaysAsync(directory, Navigate, SessionStore.InFlight);

        // A reinstall is refused meanwhile, as while any session is open.
        var reinstall = await relay.RequestAsync("tools/call", Tool(SessionToolSurface.ReinstallBrowser, new JsonObject { ["browser"] = ProvisionedBrowsers.Chromium }));

        await Assert.That(reinstall.IsToolError).IsTrue();
        await Assert.That(reinstall.ToolText).Contains(directory);

        await relay.SendAsync(Request("close", OnSession(SessionToolSurface.Close, directory)));

        var (closed, waited) = await BothAsync(relay, "close", "slow-1");
        var session = rig.Session(directory);

        await Assert.That(closed.IsToolError).IsFalse().Because(closed.Text);
        await Assert.That(waited.IsToolError).IsTrue();
        await Assert.That(waited.ToolText).IsEqualTo(SessionErrors.SessionWasClosed(Navigate, directory, session.Closed!, session.AttachedTo));
        await RowSaysAsync(directory, Navigate, SessionStore.Failed);

        await rig.TheDownloadWentOnAsync();
        await Assert.That(rig.Received(Navigate)).IsEqualTo(0);
    }

    /// <summary>A destroy ends the wait too, and says that it was a destroy.</summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ADestroyEndsTheWaitAndSaysSo()
    {
        await using var rig = await DownloadRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "destroyed");

        await SendAndWaitAsync(relay, "slow-1", directory, Navigate);
        await relay.SendAsync(Request("destroy", Tool(SessionToolSurface.Destroy, new JsonObject
        {
            ["directory"] = directory,
            [SessionToolSurface.WhyParameter] = "the suite destroying a session whose call waits",
        })));

        var (destroyed, waited) = await BothAsync(relay, "destroy", "slow-1");

        await Assert.That(destroyed.IsToolError).IsFalse().Because(destroyed.Text);
        await Assert.That(Directory.Exists(directory)).IsFalse();
        await Assert.That(waited.IsToolError).IsTrue();
        await Assert.That(waited.ToolText).IsEqualTo(SessionErrors.SessionWentWhileTheCallWaited(Navigate, directory, destroyed: true));

        await rig.TheDownloadWentOnAsync();
    }

    /// <summary>
    /// A resume with other settings opens the session again, which ends the call that waited in
    /// the session as it was; the next call waits for the same download.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AResumeWithOtherSettingsEndsTheWaitAndTheNextCallWaitsAgain()
    {
        await using var rig = await DownloadRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "opened-again");

        await SendAndWaitAsync(relay, "slow-1", directory, Navigate);

        var otherwise = Resume(directory, (RunSettingNames.Viewport, "1280x720"));

        // Held back once, which touches nothing: the call still waits.
        await Assert.That((await relay.RequestAsync("tools/call", otherwise.DeepClone().AsObject())).IsToolError).IsTrue();
        await RowSaysAsync(directory, Navigate, SessionStore.InFlight);

        await relay.SendAsync(Request("resume", otherwise));

        var (resumed, waited) = await BothAsync(relay, "resume", "slow-1");

        await Assert.That(resumed.IsToolError).IsFalse().Because(resumed.Text);
        await Assert.That(waited.IsToolError).IsTrue();
        await Assert.That(waited.ToolText).IsEqualTo(SessionErrors.SessionWentWhileTheCallWaited(Navigate, directory, destroyed: false));

        await SendAndWaitAsync(relay, "slow-2", directory, Navigate);
        rig.TheBrowserLands();

        await Assert.That((await relay.AnswerToAsync("slow-2")).Answer.Text).IsEqualTo(FrameOf("slow-2", RawAnswer));
        await Assert.That(rig.Installs.Count).IsEqualTo(1);
    }

    /// <summary>
    /// A client that goes ends its call's wait and lets its session go, as any session with no
    /// browser up, and not the download; whoever fetches the result is told what became of it.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AClientThatGoesEndsItsWaitAndNotTheDownload()
    {
        await using var rig = await DownloadRig.StartAsync();
        using var next = await rig.Background.ConnectARelayAsync();
        using var leaving = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(leaving, "left");

        await SendAndWaitAsync(leaving, "slow-1", directory, Navigate);
        rig.Clock.Advance(RelayConstants.AnswerWithin);

        var value = ValueIn((await leaving.AnswerToAsync("slow-1")).Answer);

        leaving.Dispose();
        await BackgroundServerRig.WaitUntilAsync(() => rig.Background.Host.Sessions.HeldCount is 0, "a session with no browser is held for a client that went, by a call that only waits");
        await RowSaysAsync(directory, Navigate, SessionStore.Failed);

        var ended = await FetchAsync(next, "fetch", value);

        await Assert.That(ended.IsToolError).IsTrue();
        await Assert.That(ended.ToolText).StartsWith($"'{Navigate}' was not run: nothing was sent to the browser. ");

        await rig.TheDownloadWentOnAsync();
    }

    /// <summary>
    /// A call its client cancels while it waits is over, and is not made once the browser is
    /// there; its session stays as it was.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ACancelEndsTheWaitAndTheCallIsNeverMade()
    {
        await using var rig = await DownloadRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "cancelled");

        await SendAndWaitAsync(relay, "slow-1", directory, Navigate);
        await relay.SendAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"slow-1","reason":"the suite"}}""");
        await RowSaysAsync(directory, Navigate, SessionStore.Failed);

        await SendAndWaitAsync(relay, "slow-2", directory, Configuration);
        await rig.TheDownloadWentOnAsync();

        var (answer, before) = await relay.AnswerToAsync("slow-2");

        await Assert.That(answer.Text).IsEqualTo(FrameOf("slow-2", RawAnswer));
        await Assert.That(before).IsEmpty().Because("a call its client cancelled was answered");
        await Assert.That(rig.Received(Navigate)).IsEqualTo(0);
    }

    /// <summary>
    /// A waiting call holds its session's countdown and its relay's place in an update, as every
    /// slow call does while its client is there, and the background's end ends it.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AWaitingCallHoldsTheCountdownAndTheBackgroundsEndEndsIt()
    {
        await using var rig = await DownloadRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "held");

        await SendAndWaitAsync(relay, "slow-1", directory, Navigate);
        rig.Clock.Advance(SessionTimes.ResultKeptFor * 3);

        var session = rig.Session(directory);

        await Assert.That(session.Idle!.ClosesAt).IsNull().Because("the countdown runs under a call");
        await Assert.That(session.Closed).IsNull();
        await Assert.That(rig.Background.OnlyRelay().CallInFlight).IsTrue();

        await rig.Background.Server.DisposeAsync().AsTask().WaitAsync(TestDefaults.InProcessHang);
        await rig.Background.Host.DisposeAsync().AsTask().WaitAsync(TestDefaults.InProcessHang);

        await RowSaysAsync(directory, Navigate, SessionStore.Failed);
        await Assert.That(rig.Received(Navigate)).IsEqualTo(0);
    }

    /// <summary>A call that is wrong in itself is refused at once and waits for nothing.</summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ACallWithNoReasonIsRefusedAtOnceAndDoesNotWaitFirst()
    {
        await using var rig = await DownloadRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "no-reason");
        var call = CallOf(directory, Navigate);

        _ = call["arguments"]!.AsObject().Remove(SessionToolSurface.WhyParameter);

        var refused = await relay.RequestAsync("tools/call", call);

        await Assert.That(refused.IsToolError).IsTrue();
        await Assert.That(refused.ToolText).IsEqualTo(SessionErrors.WhyMissing(Navigate));
    }

    /// <summary>
    /// A resume that is to act as a phone, and whose tabs the browser has to keep first, is held
    /// back at once for its settings, then waits for the download with the session untouched, and
    /// goes on by itself.
    /// </summary>
    /// <remarks>
    /// <b>The maintainer's 260.12, 2026-12-28.</b> <i>Previously it was refused, and asked for
    /// again "once the browser is there".</i> How it goes on is told by the double, whose browser
    /// does not keep the tabs: that answer comes from the browser that was waited for.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AResumeAsAPhoneWaitsForTheBrowserThatKeepsItsTabs()
    {
        await using var rig = await DownloadRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "phone");

        // What a Chromium that has run leaves, and all that says there may be tabs.
        _ = Directory.CreateDirectory(Path.Combine(directory, SessionLayout.ProfileFolderName, "Default"));

        var session = rig.Session(directory);
        var heldBack = await relay.RequestAsync("tools/call", Resume(directory, (RunSettingNames.Device, Phone)));

        await Assert.That(heldBack.IsToolError).IsTrue();
        await Assert.That(heldBack.ToolText).Contains($"this call asks for '{Phone}'").Because("a caller would wait for minutes to be told that its call did not go through");

        await relay.SendAsync(Request("resume", Resume(directory, (RunSettingNames.Device, Phone))));
        await rig.ItWaitsAsync(SessionToolSurface.Resume);
        rig.Clock.Advance(RelayConstants.AnswerWithin);

        var (answer, _) = await relay.AnswerToAsync("resume");
        var value = ValueIn(answer);

        await Assert.That((string)JsonNode.Parse(answer.ToolText)!["waitingFor"]!)
            .StartsWith("This call waits for the session's browser: BrowserAI is downloading chromium, and browserai_resume goes on by itself once that is there. ");
        await Assert.That(ReferenceEquals(rig.Session(directory), session) && session.Closed is null).IsTrue().Because("the resume touched the session before the browser was there");

        rig.TheBrowserLands();

        var done = await FetchAsync(relay, "fetch", value);

        await Assert.That(done.IsToolError).IsTrue();
        await Assert.That(done.ToolText).IsEqualTo(SessionErrors.TabsOfADeviceNotKept(TheSettingsPageSaid));
    }

    /// <summary>
    /// The same resume is refused when the browser cannot be downloaded, with nothing changed,
    /// and is not held back a second time for the settings its caller was told of.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AResumeAsAPhoneIsRefusedWhenTheBrowserCannotBeDownloaded()
    {
        await using var rig = await DownloadRig.StartAsync(static (directory, lands) => FakeInstaller.FailingWhenReleased(directory, InstallerSaid, lands));
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "phone-refused");

        _ = Directory.CreateDirectory(Path.Combine(directory, SessionLayout.ProfileFolderName, "Default"));

        var session = rig.Session(directory);

        await Assert.That((await relay.RequestAsync("tools/call", Resume(directory, (RunSettingNames.Device, Phone)))).ToolText).Contains($"this call asks for '{Phone}'");
        await relay.SendAsync(Request("resume", Resume(directory, (RunSettingNames.Device, Phone))));
        await rig.ItWaitsAsync(SessionToolSurface.Resume);
        rig.TheBrowserLands();

        foreach (var refused in new[]
        {
            (await relay.AnswerToAsync("resume")).Answer,
            await relay.RequestAsync("tools/call", Resume(directory, (RunSettingNames.Device, Phone))),
        })
        {
            await Assert.That(refused.IsToolError).IsTrue();
            await Assert.That(refused.ToolText).StartsWith(SessionErrors.DeviceNeedsTheBrowser(directory, "|").Split('|')[0]);
            await Assert.That(refused.ToolText).Contains(InstallerSaid);
            await Assert.That(refused.ToolText).Contains($"BrowserAI waits before it downloads again: a {SessionToolSurface.Resume} ");
        }

        await Assert.That(ReferenceEquals(rig.Session(directory), session) && session.Closed is null).IsTrue();
        await Assert.That(rig.Installs.Count).IsEqualTo(1);
    }

    /// <summary>Makes a call and waits until its row is there, by when it waits for the browser.</summary>
    private static async Task SendAndWaitAsync(BackgroundPipeClient relay, string id, string directory, string tool)
    {
        await relay.SendAsync(Request(id, CallOf(directory, tool)));
        await RowSaysAsync(directory, tool, SessionStore.InFlight);
    }

    /// <summary>Waits until a tool's newest row in the session's record says how it stands.</summary>
    private static async Task RowSaysAsync(string directory, string tool, string outcome)
    {
        var waited = Stopwatch.StartNew();

        while (true)
        {
            var row = (await RecordedSession.LogOfAsync(directory)).LastOrDefault(entry => entry.Tool == tool);

            if (row is not null && row.Outcome == outcome)
            {
                return;
            }

            if (waited.Elapsed > TestDefaults.InProcessHang)
            {
                throw new TimeoutException($"The row of '{tool}' says '{row?.Outcome ?? "nothing, because there is none"}' and not '{outcome}'.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }
    }

    /// <summary>The answers to two requests, whichever came first.</summary>
    private static async Task<(WireFrame Answer, WireFrame Other)> BothAsync(BackgroundPipeClient relay, string id, string other)
    {
        var (answer, before) = await relay.AnswerToAsync(id);

        return (answer, before.FirstOrDefault(frame => frame.IdText == other) ?? (await relay.AnswerToAsync(other)).Answer);
    }

    /// <summary>Everything the background sent before it answered a request made now.</summary>
    private static async Task<List<WireFrame>> FramesBeforeABarrierAsync(BackgroundPipeClient relay)
    {
        var id = $"barrier-{Guid.NewGuid():N}";

        await relay.SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = "tools/list", ["params"] = new JsonObject() }.ToJsonString());

        return (await relay.AnswerToAsync(id)).Before;
    }

    private static async Task<WireFrame> FetchAsync(BackgroundPipeClient relay, string id, string value)
    {
        await relay.SendAsync(WaitCall(id, value));
        return (await relay.AnswerToAsync(id)).Answer;
    }

    private static string ValueIn(WireFrame answer) =>
        JsonNode.Parse(answer.ToolText) is JsonObject said && (string?)said["status"] is StillRunningText.Status
            ? (string?)said[SessionToolSurface.CallParameter] ?? throw new InvalidOperationException($"The answer carries no value: {answer.Text}")
            : throw new InvalidOperationException($"The answer is not still_running: {answer.Text}");

    private static string FrameOf(string id, string result) => $$"""{"jsonrpc":"2.0","id":"{{id}}","result":{{result}}}""";

    private static string WaitCall(string id, string value) =>
        Request(id, Tool(SessionToolSurface.WaitForResult, new JsonObject { [SessionToolSurface.CallParameter] = value }));

    private static string Request(string id, JsonObject call) =>
        new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = "tools/call", ["params"] = call }.ToJsonString();

    private static JsonObject Tool(string name, JsonObject arguments) => new() { ["name"] = name, ["arguments"] = arguments };

    private static JsonObject OnSession(string tool, string directory) => Tool(tool, new JsonObject
    {
        [SessionToolSurface.SessionParameter] = directory,
        [SessionToolSurface.WhyParameter] = "the suite meeting a browser that is still being downloaded",
    });

    private static JsonObject CallOf(string directory, string tool)
    {
        var call = OnSession(tool, directory);

        if (tool is Navigate)
        {
            call["arguments"]!["url"] = "data:text/html,<h1>ok</h1>";
        }

        return call;
    }

    private static JsonObject Init(string directory) =>
        Tool(SessionToolSurface.Init, Settings(directory, "purpose", "a session made before its browser is there"));

    private static JsonObject Resume(string directory, (string Name, string Value) setting)
    {
        var arguments = Settings(directory, SessionToolSurface.WhyParameter, "the suite resuming it with another setting");

        arguments[setting.Name] = setting.Value;
        return Tool(SessionToolSurface.Resume, arguments);
    }

    private static JsonObject Settings(string directory, string own, string says) => new()
    {
        ["directory"] = directory,
        [own] = says,
        [RunSettingNames.Headed] = false,
        [RunSettingNames.Transcript] = false,
        [RunSettingNames.CaptureNetwork] = false,
        [IdleSetting.ParameterName] = SessionTimes.HiddenIdleMinutes,
    };

    /// <summary>A background with an empty browsers folder, whose installer ends when the arm says so.</summary>
    private sealed class DownloadRig : IAsyncDisposable
    {
        private readonly TaskCompletionSource _lands = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _snapshot = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentQueue<FakeInstaller> _installs = new();

        private DownloadRig()
        {
        }

        /// <summary>The clock the calls are answered on.</summary>
        public ManualClock Clock { get; } = new();

        public RigSessionEnvironment Sessions { get; private set; } = null!;

        public BackgroundServerRig Background { get; private set; } = null!;

        /// <summary>Every run of the installer.</summary>
        public IReadOnlyList<FakeInstaller> Installs => [.. _installs];

        /// <summary>Starts it.</summary>
        /// <param name="installer">The installer's run, handed the browser's folder and the arm's word; or one that brings the browser.</param>
        /// <param name="timers">The download's clocks, or a look every 20 milliseconds.</param>
        /// <returns>The rig.</returns>
        public static async Task<DownloadRig> StartAsync(Func<string, Task, FakeInstaller>? installer = null, ProvisioningTimers? timers = null)
        {
            var rig = new DownloadRig();
            var run = installer ?? FakeInstaller.SucceedingWhenReleased;

            rig.Sessions = await RigSessionEnvironment.CreateAsync(
                child =>
                {
                    child.Tools[Navigate] = new FakeToolBehaviour { RawResult = RawAnswer };
                    child.Tools[Configuration] = new FakeToolBehaviour { RawResult = RawAnswer };
                    child.Tools[Snapshot] = new FakeToolBehaviour { RawResult = RawAnswer, HoldUntil = rig._snapshot.Task };
                    child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
                    child.Tools["browser_run_code_unsafe"] = new FakeToolBehaviour { RawResult = $$"""{"isError":true,"content":[{"type":"text","text":"{{TheSettingsPageSaid}}"}]}""" };
                },
                installer: (_, root) =>
                {
                    var started = run(Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName), rig._lands.Task);

                    rig._installs.Enqueue(started);
                    return started;
                },
                timers: timers ?? new ProvisioningTimers { Poll = TimeSpan.FromMilliseconds(20) },
                opensDefaultSession: false,
                clock: rig.Clock);

            try
            {
                rig.Background = await BackgroundServerRig.StartAsync(sessions: rig.Sessions);
                return rig;
            }
            catch
            {
                await rig.Sessions.DisposeAsync();
                throw;
            }
        }

        public string FolderOf(string name) => SessionPath.For(Path.Combine(Sessions.Root, name)).FullPath;

        public LiveSession Session(string directory) =>
            Background.Host.Sessions.Find(directory) ?? throw new InvalidOperationException($"No session is held at '{directory}'.");

        public async Task<string> OpenAsync(BackgroundPipeClient relay, string name)
        {
            var directory = FolderOf(name);
            var opened = await relay.RequestAsync("tools/call", Init(directory));

            return opened.IsToolError
                ? throw new InvalidOperationException($"The arm could not open '{directory}': {opened.ToolText}")
                : directory;
        }

        /// <summary>The installer ends, now.</summary>
        public void TheBrowserLands() => _lands.SetResult();

        /// <summary>Lets the double's <c>browser_snapshot</c> answer.</summary>
        public void LetTheSnapshotGo() => _snapshot.SetResult();

        /// <summary>How many calls of a tool reached a browser server.</summary>
        public int Received(string tool) =>
            Sessions.SessionChildren.Sum(child => child.ToolCallsReceived.Count(received => received == tool));

        /// <summary>Waits until a request waits for a result, with its own bound running, so the clock may move.</summary>
        public Task WaitIsArmedAsync() =>
            BackgroundServerRig.WaitUntilAsync(() => Background.Host.SlowCalls.Waiting is 1, "a request should wait for a result, and none does");

        /// <summary>Waits until the log says that a tool with no row of its own waits for the browser.</summary>
        public Task ItWaitsAsync(string tool) =>
            BackgroundServerRig.WaitUntilAsync(
                () => Background.Logs.Records.Any(record => record.Message.StartsWith($"'{tool}' on the session at ", StringComparison.Ordinal) && record.Message.Contains(" waits until ", StringComparison.Ordinal)),
                $"'{tool}' never waited for the browser");

        /// <summary>The download was not stopped by what ended the wait: it lands, and it was the only one.</summary>
        public async Task TheDownloadWentOnAsync()
        {
            await Assert.That(Installs.Single().WasStopped).IsFalse();
            TheBrowserLands();

            var status = await Sessions.Provisioner.WaitAsync(ProvisionedBrowsers.Chromium);

            await Assert.That(status.State).IsEqualTo(ProvisioningState.Installed).Because(status.Detail);
            await Assert.That(Installs.Count).IsEqualTo(1);
        }

        public async ValueTask DisposeAsync()
        {
            await Background.DisposeAsync();
            await Sessions.DisposeAsync();
        }
    }
}
