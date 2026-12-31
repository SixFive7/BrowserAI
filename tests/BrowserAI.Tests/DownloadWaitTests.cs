// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.Proxy;
using BrowserAI.Relay;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// A call that needs a browser which is still being downloaded waits for it and then runs: what its caller is told
/// meanwhile, and everything that ends the wait.
/// </summary>
/// <remarks>
/// The 45 seconds and the hour run on a clock the test moves. The installer is a double that ends when the test says
/// so, and BrowserAI looks at it every 20 milliseconds of real time.
/// </remarks>
internal sealed class DownloadWaitTests
{
    private const string Navigate = "browser_navigate";

    private const string Snapshot = "browser_snapshot";

    private const string Configuration = "browser_get_config";

    private const string Record = ProvisionedBrowsers.RecordingTool;

    private const string Phone = "Pixel 7";

    private const string InstallerSaid = "the suite's mirror hung up";

    private const string TheSettingsPageSaid = "the settings page of the suite's double did not open";

    private const string RawAnswer = """{"content":[{"type":"text","text":"done"}],"isError":false}""";

    /// <summary>
    /// After 45 seconds the call is answered <c>still_running</c> with the words every slow call has and a sentence about
    /// the download after them. Once the browser is there it runs on the same browser server, and its result is fetched.
    /// </summary>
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

        // One tick before the bound nothing has been said, as with every other slow call.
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
    /// Once the browser is there, a call that is slow for a reason of its own says nothing of a download. It also counts
    /// as running, so its session is kept when its client goes.
    /// </summary>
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
        await WaitUntilAsync(() => rig.Received(Snapshot) is 1, "the call never went on to the browser server");
        await Assert.That(rig.Session(directory).HasACallRunning).IsTrue();

        rig.Clock.Advance(RelayConstants.AnswerWithin);

        var (answer, _) = await leaving.AnswerToAsync("slow-1");
        var value = ValueIn(answer);

        await Assert.That(answer.ToolText).IsEqualTo(StillRunningText.Of(value, Snapshot, RelayConstants.AnswerWithin, directory));

        leaving.Dispose();
        await WaitUntilAsync(() => rig.Session(directory).IsDetached, "the session still counts as driven by a client that went");
        await Assert.That(rig.Background.Host.Sessions.HeldCount).IsEqualTo(1);

        rig.LetTheSnapshotGo();
        await Assert.That((await FetchAsync(next, "fetch", value)).Text).IsEqualTo(FrameOf("fetch", RawAnswer));
    }

    /// <summary>
    /// <c>browser_get_config</c> is among them: it looks as if it needs no browser, but Playwright resolves the
    /// browser's executable before it answers.
    /// </summary>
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
    /// A recording that is written by <c>ffmpeg</c> waits for it, because the browser alone would answer that it is
    /// missing. Nothing else waits: a navigation runs, and so does a recording that Chromium writes itself.
    /// </summary>
    [Test]
    public async Task ARecordingWaitsForItsRecorderAndNothingElseDoes()
    {
        await using var rig = await DownloadRig.StartAsync(static (directory, lands) => FakeInstaller.BringingTheHelpersLater(directory, lands));
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "records");

        await Assert.That((await relay.RequestAsync("tools/call", CallOf(directory, Navigate))).ToolText).IsEqualTo("done");

        await relay.SendAsync(Request("webm", Recording(directory, "clip.webm")));
        await RowSaysAsync(directory, Record, SessionStore.InFlight);
        rig.Clock.Advance(RelayConstants.AnswerWithin);

        var (answer, _) = await relay.AnswerToAsync("webm");

        await Assert.That((string)JsonNode.Parse(answer.ToolText)!["waitingFor"]!)
            .IsEqualTo("This call waits for what it records with: BrowserAI is downloading ffmpeg, a small program that writes the video, and browser_start_video goes on by itself once that is there.");
        await Assert.That(rig.Received(Record)).IsEqualTo(0).Because("the browser server was asked before the recorder was there");

        await Assert.That((await relay.RequestAsync("tools/call", CallOf(directory, Navigate))).ToolText).IsEqualTo("done");
        await Assert.That((await relay.RequestAsync("tools/call", Recording(directory, "clip.mp4"))).ToolText).IsEqualTo("done");
        await Assert.That(rig.Received(Record)).IsEqualTo(1);

        rig.TheBrowserLands();

        await Assert.That((await FetchAsync(relay, "fetch", ValueIn(answer))).ToolText).IsEqualTo("done");
        await Assert.That(rig.Received(Record)).IsEqualTo(2);
        await Assert.That(rig.Installs.Count).IsEqualTo(1);
    }

    /// <summary>
    /// A recording that waits for the browser and its recorder has the calls behind it wait for the browser with it, and
    /// not for the recorder, which comes after the browser.
    /// </summary>
    [Test]
    public async Task ACallBehindARecordingGoesOnceTheBrowserIsThere()
    {
        var browser = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var rig = await DownloadRig.StartAsync((directory, lands) => FakeInstaller.BringingTheHelpersLater(directory, lands, browser: browser.Task));
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "records-first");

        await relay.SendAsync(Request("webm", Recording(directory, "clip.webm")));
        await RowSaysAsync(directory, Record, SessionStore.InFlight);
        await SendAndWaitAsync(relay, "behind", directory, Navigate);
        await Assert.That(rig.Received(Navigate)).IsEqualTo(0).Because("the browser server was asked before its browser was there");

        browser.SetResult();

        await Assert.That((await relay.AnswerToAsync("behind")).Answer.Text).IsEqualTo(FrameOf("behind", RawAnswer));
        await Assert.That(rig.Received(Record)).IsEqualTo(0).Because("the browser server was asked before the recorder was there");

        rig.TheBrowserLands();

        await Assert.That((await relay.AnswerToAsync("webm")).Answer.Text).IsEqualTo(FrameOf("webm", RawAnswer));
        await Assert.That(rig.Installs.Count).IsEqualTo(1);
    }

    /// <summary>
    /// A recording that waited for the browser alone keeps its place, so the page that it is to record is opened after it
    /// begins.
    /// </summary>
    [Test]
    public async Task ARecordingWhoseRecorderIsThereGoesBeforeTheCallsBehindIt()
    {
        await using var rig = await DownloadRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        await InstallationMarker.WriteHelpersAsync(rig.Sessions.Environment.Paths.BrowsersDirectory);

        var directory = await rig.OpenAsync(relay, "records-the-first-page");

        await relay.SendAsync(Request("webm", Recording(directory, "clip.webm")));
        await RowSaysAsync(directory, Record, SessionStore.InFlight);
        await SendAndWaitAsync(relay, "behind", directory, Navigate);
        await Assert.That(rig.Received(Record)).IsEqualTo(0).Because("the browser server was asked before its browser was there");

        rig.TheBrowserLands();

        var (navigated, recorded) = await BothAsync(relay, "behind", "webm");

        await Assert.That(navigated.Text).IsEqualTo(FrameOf("behind", RawAnswer));
        await Assert.That(recorded.Text).IsEqualTo(FrameOf("webm", RawAnswer));
        await Assert.That(string.Join(' ', rig.Sessions.SessionChildren.Single().ToolCallsReceived)).IsEqualTo($"{Record} {Navigate}");
    }

    /// <summary>
    /// A recording that finds the recorder there goes behind an earlier one that still waits for it, because the wait looks
    /// once a second and a call that comes between two looks knows more. It holds up nothing else meanwhile.
    /// </summary>
    [Test]
    public async Task ARecordingGoesBehindAnEarlierOneThatHasNotSeenItsRecorderYet()
    {
        var downloads = new ManualClock();

        await using var rig = await DownloadRig.StartAsync(
            static (directory, lands) => FakeInstaller.BringingTheHelpersLater(directory, lands),
            new ProvisioningTimers { Poll = TimeSpan.FromMinutes(1), LongestLook = TimeSpan.FromHours(1), Clock = downloads });
        using var relay = await rig.Background.ConnectARelayAsync();

        var root = rig.Sessions.Environment.Paths.BrowsersDirectory;

        await InstallationMarker.WriteAsync(Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName));

        var directory = await rig.OpenAsync(relay, "records-between-two-looks");

        await WaitUntilAsync(() => downloads.TimersCreated is 1, "the install of the recorder was never watched");
        await relay.SendAsync(Request("one", Recording(directory, "one.webm")));
        await WaitUntilAsync(() => downloads.TimersCreated is 2, "the first recording never waited for the recorder");

        // The recorder is there, and the first recording sees it at its next look.
        await InstallationMarker.WriteHelpersAsync(root);
        await relay.SendAsync(Request("two", Recording(directory, "two.webm")));

        await Assert.That((await relay.RequestAsync("tools/call", CallOf(directory, Navigate))).ToolText).IsEqualTo("done");
        await Assert.That(string.Join(' ', rig.Recorded())).IsEmpty().Because("the second recording went before the first");

        downloads.Advance(TimeSpan.FromMinutes(1));

        var (second, first) = await BothAsync(relay, "two", "one");

        await Assert.That(first.Text).IsEqualTo(FrameOf("one", RawAnswer));
        await Assert.That(second.Text).IsEqualTo(FrameOf("two", RawAnswer));
        await Assert.That(string.Join(' ', rig.Recorded())).IsEqualTo("one.webm two.webm");
    }

    /// <summary>
    /// The recordings that wait go to the browser in the order they came. One that is cancelled meanwhile is not made and
    /// holds up neither the other tools nor the recording behind it.
    /// </summary>
    [Test]
    public async Task RecordingsThatWaitKeepTheirOrderAndACancelledOneHoldsUpNobody()
    {
        await using var rig = await DownloadRig.StartAsync(static (directory, lands) => FakeInstaller.BringingTheHelpersLater(directory, lands));
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "records-in-order");

        await Assert.That((await relay.RequestAsync("tools/call", CallOf(directory, Navigate))).ToolText).IsEqualTo("done");

        foreach (var clip in new[] { "one", "two", "three" })
        {
            await relay.SendAsync(Request(clip, Recording(directory, $"{clip}.webm")));
        }

        await RowsInFlightAsync(directory, Record, calls: 3);

        await relay.SendAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"one","reason":"the suite"}}""");
        await RowsInFlightAsync(directory, Record, calls: 2);
        await Assert.That((await relay.RequestAsync("tools/call", CallOf(directory, Navigate))).ToolText).IsEqualTo("done");

        rig.TheBrowserLands();

        var (last, before) = await relay.AnswerToAsync("three");
        var second = before.SingleOrDefault(static frame => frame.IdText is "two") ?? (await relay.AnswerToAsync("two")).Answer;

        await Assert.That(last.Text).IsEqualTo(FrameOf("three", RawAnswer));
        await Assert.That(second.Text).IsEqualTo(FrameOf("two", RawAnswer));
        await Assert.That(string.Join(' ', rig.Recorded())).IsEqualTo("two.webm three.webm");
    }

    /// <summary>
    /// A recording whose recorder cannot be downloaded is refused with what the install said, and does not say that the
    /// browser is missing. The other tools go on.
    /// </summary>
    [Test]
    public async Task ARecordingWhoseRecorderCannotBeDownloadedIsToldSo()
    {
        await using var rig = await DownloadRig.StartAsync(static (directory, lands) => FakeInstaller.BringingTheHelpersLater(directory, lands, InstallerSaid));
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "cannot-record");

        await Assert.That((await relay.RequestAsync("tools/call", CallOf(directory, Navigate))).ToolText).IsEqualTo("done");

        await relay.SendAsync(Request("webm", Recording(directory, "clip.webm")));
        await RowSaysAsync(directory, Record, SessionStore.InFlight);
        rig.TheBrowserLands();

        foreach (var refused in new[]
        {
            (await relay.AnswerToAsync("webm")).Answer,
            await relay.RequestAsync("tools/call", Recording(directory, "clip.webm")),
        })
        {
            await Assert.That(refused.IsToolError).IsTrue();
            await Assert.That(refused.ToolText).StartsWith(SessionErrors.RecorderNotInstalled(Record, ProvisionedBrowsers.Chromium, "|").Split('|')[0]);
            await Assert.That(refused.ToolText).Contains(InstallerSaid);
            await Assert.That(refused.ToolText).Contains("BrowserAI waits before it downloads again");
        }

        await Assert.That(rig.Received(Record)).IsEqualTo(0);
        await Assert.That((await relay.RequestAsync("tools/call", CallOf(directory, Navigate))).ToolText).IsEqualTo("done");
        await Assert.That(rig.Installs.Count).IsEqualTo(1);
    }

    /// <summary>
    /// The call that waited gets the failure, with the pause before a new try. The next call gets it at once and starts
    /// no download.
    /// </summary>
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
    /// No wait is for ever: a download that writes nothing is stopped by the cap every download has. The download's own
    /// clock is moved by the test here, a minute at a time.
    /// </summary>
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
        var minutes = 0;

        await WaitUntilAsync(
            () =>
            {
                if (!answering.IsCompleted)
                {
                    minutes++;
                    downloads.Advance(TimeSpan.FromMinutes(1));
                }

                return answering.IsCompleted;
            },
            "the call was not answered, however far the clock of the download was moved");
        await OutputLine.SayAsync($"The call was answered {minutes.ToString(CultureInfo.InvariantCulture)} minutes into the download, by the download's own clock.");

        var (ended, _) = await answering;

        await Assert.That(ended.IsToolError).IsTrue();
        await Assert.That(ended.ToolText).StartsWith(SessionErrors.BrowserNotInstalled(Navigate, directory, "|").Split('|')[0]);
        await Assert.That(ended.ToolText).Contains("wrote nothing at all under");
        await Assert.That(rig.Installs.Single().WasStopped).IsTrue();
    }

    /// <summary>
    /// The tools that need no browser answer while a call of the same session waits. A close ends the wait, says so, and
    /// leaves the download running.
    /// </summary>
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
    /// A resume with other settings opens the session again, which ends the call that waited in it. The next call waits
    /// for the same download.
    /// </summary>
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
    /// The session goes as well, like any session with no browser up. Whoever fetches the result is told what became of
    /// the call.
    /// </summary>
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
        await WaitUntilAsync(() => rig.Background.Host.Sessions.HeldCount is 0, "a session with no browser is held for a client that went, by a call that only waits");
        await RowSaysAsync(directory, Navigate, SessionStore.Failed);

        var ended = await FetchAsync(next, "fetch", value);

        await Assert.That(ended.IsToolError).IsTrue();
        await Assert.That(ended.ToolText).StartsWith($"'{Navigate}' was not run: nothing was sent to the browser. ");

        await rig.TheDownloadWentOnAsync();
    }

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
    /// A waiting call holds its session's countdown, and holds back an update, as every slow call does while its client
    /// is there.
    /// </summary>
    [Test]
    public async Task AWaitingCallHoldsTheCountdownAndTheBackgroundsEndEndsIt()
    {
        await using var rig = await DownloadRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "held");

        await SendAndWaitAsync(relay, "slow-1", directory, Navigate);

        var session = rig.Session(directory);

        // The call's row is there a moment before the call holds the countdown. A clock that moved in between would close
        // the browser.
        await WaitUntilAsync(() => session.Idle!.ClosesAt is null, "the call never held the countdown");
        rig.Clock.Advance(RelayConstants.AnswerWithin);

        _ = ValueIn((await relay.AnswerToAsync("slow-1")).Answer);

        await Assert.That(session.Idle!.ClosesAt).IsNull().Because("the countdown runs under a call that was told that it still runs");
        rig.Clock.Advance(SessionTimes.ResultKeptFor * 3);

        // A countdown that has run out has no moment ahead either, and only the second answer tells it from one that is
        // held: that one always ends a whole period from now.
        await Assert.That(session.Idle!.ClosesAt).IsNull().Because("the countdown runs under a call");
        await Assert.That(session.Idle!.CountdownEndsAt).IsEqualTo(rig.Clock.GetUtcNow() + session.Idle.Period).Because("the countdown ran out under a call");
        await Assert.That(session.Closed).IsNull();
        await Assert.That(rig.Background.OnlyRelay().CallInFlight).IsTrue();

        await rig.Background.Server.DisposeAsync().AsTask().WaitAsync(TestDefaults.InProcessHang);
        await rig.Background.Host.DisposeAsync().AsTask().WaitAsync(TestDefaults.InProcessHang);

        await RowSaysAsync(directory, Navigate, SessionStore.Failed);
        await Assert.That(rig.Received(Navigate)).IsEqualTo(0);
    }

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
    /// To act as a phone, the browser first has to be set to keep the session's tabs, so the resume needs the browser.
    /// It is held back at once for its settings, and only then waits, with the session untouched. The double's browser
    /// does not keep the tabs, and that answer shows that the resume went on by itself.
    /// </summary>
    [Test]
    public async Task AResumeAsAPhoneWaitsForTheBrowserThatKeepsItsTabs()
    {
        await using var rig = await DownloadRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = await rig.OpenAsync(relay, "phone");

        // What a Chromium that has run leaves, which is all that says there may be tabs.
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
        await Assert.That(done.ToolText).Contains(SessionErrors.TabsOfADeviceNotKept(TheSettingsPageSaid));
    }

    /// <summary>
    /// The wait for the browser is long, and the resume begins again after it. It opens the session that it read before,
    /// and no other one that stands in the folder by then.
    /// </summary>
    /// <param name="open">Whether the session was open when the resume came.</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AResumeThatWaitedForTheBrowserOpensNoOtherSessionThere(bool open)
    {
        await using var rig = await DownloadRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = open ? await rig.OpenAsync(relay, "phone-replaced") : await plantAsync(rig.FolderOf("phone-replaced"));
        var other = await plantAsync(rig.FolderOf("phone-replacement"));

        _ = Directory.CreateDirectory(Path.Combine(directory, SessionLayout.ProfileFolderName, "Default"));

        if (open)
        {
            await Assert.That((await relay.RequestAsync("tools/call", Resume(directory, (RunSettingNames.Device, Phone)))).ToolText).Contains($"this call asks for '{Phone}'");
        }

        await relay.SendAsync(Request("resume", Resume(directory, (RunSettingNames.Device, Phone))));
        await rig.ItWaitsAsync(SessionToolSurface.Resume);

        var destroyed = await relay.RequestAsync("tools/call", Tool(SessionToolSurface.Destroy, new JsonObject { ["directory"] = directory, ["why"] = "the suite putting another session in its place" }));

        await Assert.That(destroyed.IsToolError).IsFalse().Because(destroyed.ToolText);
        await KeptOnRed.MoveOnceOthersLetGoAsync(other, directory);

        var before = (await SessionLock.ReadRecordAsync(SessionPath.For(directory)))!;

        rig.TheBrowserLands();

        var refused = (await relay.AnswerToAsync("resume")).Answer;
        var after = (await SessionLock.ReadRecordAsync(SessionPath.For(directory)))!;

        await Assert.That(refused.IsToolError).IsTrue();
        await Assert.That(refused.ToolText).Contains(SessionErrors.SessionWasDeletedWhileTheCallWaited(directory, another: true));
        await Assert.That((after.Origin, after.HolderHistory.Count, after.LogLength)).IsEqualTo((before.Origin, before.HolderHistory.Count, before.LogLength));

        static async Task<string> plantAsync(string folder)
        {
            var path = SessionPath.For(folder);

            SessionFolders.Create(path);
            await (await SessionLock.TryAcquireAsync(
                path,
                new SessionLockRequest { Browser = ProvisionedBrowsers.Chromium, Purpose = "a session the suite put there" },
                NullLogger.Instance)).Acquired!.DisposeAsync();

            return path.FullPath;
        }
    }

    /// <summary>
    /// An init over a profile that a browser has run on can meet tabs too, so as a phone it waits for the browser like a
    /// resume, after it was held back once for the folder's contents and before it makes anything. The double's browser
    /// does not keep the tabs, and that answer shows that the init went on by itself.
    /// </summary>
    [Test]
    public async Task AnInitAsAPhoneOverAProfileWaitsForTheBrowserThatKeepsItsTabs()
    {
        await using var rig = await DownloadRig.StartAsync();
        using var relay = await rig.Background.ConnectARelayAsync();

        var directory = rig.FolderOf("adopted-as-a-phone");

        _ = Directory.CreateDirectory(Path.Combine(directory, SessionLayout.ProfileFolderName, "Default"));

        await Assert.That((await relay.RequestAsync("tools/call", asAPhone())).IsToolError).IsTrue().Because("a folder that holds something is held back once");

        await relay.SendAsync(Request("init", asAPhone()));
        await rig.ItWaitsAsync(SessionToolSurface.Init);
        rig.Clock.Advance(RelayConstants.AnswerWithin);

        var (answer, _) = await relay.AnswerToAsync("init");

        await Assert.That((string)JsonNode.Parse(answer.ToolText)!["waitingFor"]!)
            .StartsWith("This call waits for the session's browser: BrowserAI is downloading chromium, and browserai_init goes on by itself once that is there. ");
        await Assert.That(File.Exists(Path.Combine(directory, SessionLayout.LockFileName))).IsFalse().Because("the init made the session before the browser was there");

        rig.TheBrowserLands();

        var done = await FetchAsync(relay, "fetch", ValueIn(answer));

        await Assert.That(done.IsToolError).IsTrue();
        await Assert.That(done.ToolText).Contains(SessionErrors.TabsOfADeviceNotKept(TheSettingsPageSaid));

        JsonObject asAPhone()
        {
            var call = Init(directory);

            call["arguments"]![RunSettingNames.Device] = Phone;
            return call;
        }
    }

    /// <summary>
    /// Nothing is changed, and the same resume is not held back a second time for the settings its caller was told of.
    /// </summary>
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
            await Assert.That(refused.ToolText).StartsWith(SessionErrors.DeviceNeedsTheBrowser(SessionToolSurface.Resume, directory, "|").Split('|')[0]);
            await Assert.That(refused.ToolText).Contains(InstallerSaid);
            await Assert.That(refused.ToolText).Contains($"BrowserAI waits before it downloads again: a {SessionToolSurface.Resume} ");
        }

        await Assert.That(ReferenceEquals(rig.Session(directory), session) && session.Closed is null).IsTrue();
        await Assert.That(rig.Installs.Count).IsEqualTo(1);
    }

    /// <summary>Makes a call and waits until its row is in the record, by when it waits for the browser.</summary>
    private static async Task SendAndWaitAsync(BackgroundPipeClient relay, string id, string directory, string tool)
    {
        await relay.SendAsync(Request(id, CallOf(directory, tool)));
        await RowSaysAsync(directory, tool, SessionStore.InFlight);
    }

    /// <summary>Waits until a tool's newest row in the session's record has this outcome.</summary>
    private static Task RowSaysAsync(string directory, string tool, string outcome) =>
        RowsSayAsync(directory, tool, rows => rows is [.., var newest] && newest == outcome, $"end in '{outcome}'");

    /// <summary>Waits until this many of a tool's rows are of calls that have not ended.</summary>
    private static Task RowsInFlightAsync(string directory, string tool, int calls) =>
        RowsSayAsync(directory, tool, rows => rows.Count(static outcome => outcome == SessionStore.InFlight) == calls, $"have {calls} in flight");

    private static async Task RowsSayAsync(string directory, string tool, Func<List<string>, bool> asked, string what)
    {
        List<string> rows = [];

        if (!await WaitForAsync(async () => asked(rows = [.. (await RecordedSession.LogOfAsync(directory)).Where(entry => entry.Tool == tool).Select(static entry => entry.Outcome)])))
        {
            throw new TimeoutException($"The rows of '{tool}' say '{string.Join("', '", rows)}' and do not {what}.");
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

        await relay.SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = "ping" }.ToJsonString());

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

    private static JsonObject Recording(string directory, string filename)
    {
        var call = OnSession(Record, directory);

        call["arguments"]!["filename"] = filename;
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

    /// <summary>A background with an empty browsers folder, whose installer ends when the test says so.</summary>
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

        /// <summary>Starts the background, by default with an installer that brings the browser.</summary>
        /// <param name="installer">Makes a run of the installer from the browser's folder and the task that ends it.</param>
        /// <param name="timers">The download's clocks. By default BrowserAI looks every 20 milliseconds.</param>
        public static async Task<DownloadRig> StartAsync(Func<string, Task, FakeInstaller>? installer = null, ProvisioningTimers? timers = null)
        {
            var rig = new DownloadRig();
            var run = installer ?? FakeInstaller.SucceedingWhenReleased;

            rig.Sessions = await RigSessionEnvironment.CreateAsync(
                child =>
                {
                    child.Tools[Navigate] = new FakeToolBehaviour { RawResult = RawAnswer };
                    child.Tools[Configuration] = new FakeToolBehaviour { RawResult = RawAnswer };
                    child.Tools[Record] = new FakeToolBehaviour { RawResult = RawAnswer };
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

        /// <summary>The installer ends now.</summary>
        public void TheBrowserLands() => _lands.SetResult();

        /// <summary>Lets the double's <c>browser_snapshot</c> answer.</summary>
        public void LetTheSnapshotGo() => _snapshot.SetResult();

        /// <summary>How many calls of a tool reached a browser server.</summary>
        public int Received(string tool) =>
            Sessions.SessionChildren.Sum(child => child.ToolCallsReceived.Count(received => received == tool));

        /// <summary>The files of the recordings that reached a browser server, in the order they came there.</summary>
        public IEnumerable<string> Recorded() =>
            Sessions.SessionChildren
                .SelectMany(static child => child.FramesReceived)
                .Select(static frame => JsonNode.Parse(frame)!["params"])
                .Where(static asked => (string?)asked?["name"] is Record)
                .Select(static asked => (string)asked!["arguments"]!["filename"]!);

        /// <summary>
        /// Waits until a request waits for a result. Its own bound runs by then, so the test may move the clock.
        /// </summary>
        public Task WaitIsArmedAsync() =>
            WaitUntilAsync(() => Background.Host.SlowCalls.Waiting is 1, "a request should wait for a result, and none does");

        /// <summary>Waits until the log says that a tool with no row of its own waits for the browser.</summary>
        public Task ItWaitsAsync(string tool) =>
            WaitUntilAsync(
                () => Background.Logs.Records.Any(record => record.Message.StartsWith($"'{tool}' on the session at ", StringComparison.Ordinal) && record.Message.Contains(" waits until ", StringComparison.Ordinal)),
                $"'{tool}' never waited for the browser");

        /// <summary>The download was not stopped by what ended the wait: it lands, and it was the only one.</summary>
        public async Task TheDownloadWentOnAsync()
        {
            // On a busy PC a call can wait before the installer has started.
            await WaitUntilAsync(() => Installs.Count is 1, "the download never started");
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
