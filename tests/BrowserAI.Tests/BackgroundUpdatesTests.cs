// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Proxy;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// The background's update core: the ten-minute check and its record, the pack-id check, what holds a
/// downloaded update, the question to the relays, the person's install-now, and what the toast and the page
/// read.
/// </summary>
/// <remarks>
/// In process, with every seam a double and the clock a <see cref="ManualClock"/>
/// (<see cref="BackgroundUpdateRig"/>). Nothing touches Velopack and nothing waits on real time: a countdown is
/// asserted one tick short of its end and then at it.
/// </remarks>
internal sealed class BackgroundUpdatesTests
{
    private static readonly TimeSpan OneTick = TimeSpan.FromTicks(ManualClock.OneTick);

    /// <summary>
    /// A newer version that a check finds right before an install that asks nobody begins comes first: the package that
    /// was about to be handed over is deleted by that download. No app stays refused, and the newer one installs once it
    /// is there.
    /// </summary>
    [Test]
    public async Task AnInstallThatAsksNobodyDoesNotBeginWhileANewerVersionIsDownloaded()
    {
        using var rig = new BackgroundUpdateRig();
        var check = new TaskCompletionSource<UpdateCandidate?>();
        var look = new TaskCompletionSource<InstallFolderReading>();

        rig.Client.StagedCandidate = BackgroundUpdateRig.Candidate("1.2.0");
        rig.Client.CheckWaits = check;
        rig.Client.DownloadWaits = true;
        rig.Folder.Waits = look;

        // The check answers at the moment at which nothing holds the older one any more.
        rig.Relays.BeforeItCloses = () => _ = check.TrySetResult(BackgroundUpdateRig.Candidate("1.3.0"));

        _ = await rig.StartAsync();
        await WaitUntilAsync(() => rig.Client.Checks is 1, "nothing was checked");
        look.SetResult(InstallFolderReading.Clear);
        await WaitUntilAsync(() => settled(() => rig.Client.Downloads is 1 || rig.EventsStartingWith("apply").Count > 0), "nothing went on after the check answered");

        await Assert.That(rig.EventsStartingWith("apply")).IsEmpty().Because("a package was handed over that the download deletes");
        await Assert.That(rig.Relays.ClosedToNewcomers).IsFalse().Because("no update installs, and an app that connects now would be refused");

        rig.Client.FinishDownload();
        await WaitUntilAsync(() => settled(() => rig.EventsStartingWith("apply").Count is 1), "the newer version was not installed");

        await Assert.That(rig.EventsStartingWith("apply")[0]).StartsWith("apply 1.3.0 ");

        bool settled(Func<bool> condition)
        {
            rig.Settle();
            return condition();
        }
    }

    // The check, its interval and its record.

    /// <summary>The record is the real file, so this is the round trip a restart makes through the disk.</summary>
    [Test]
    public async Task TheRecordOfTheLastCheckSurvivesARestartAndNoSecondCheckRunsInsideTheInterval()
    {
        using var scratch = await ScratchDirectory.CreateAsync("update-stamp-restart");
        using var rig = new BackgroundUpdateRig { Stamp = UpdateCheckStampFile.In(scratch.Path) };

        // No record yet: the first run checks at once. The check follows the record's write, which lands after the
        // start has returned.
        var first = await rig.StartAsync();

        await rig.Client.ChecksReachAsync(1);
        await Assert.That(rig.Client.Checks).IsEqualTo(1);
        await Assert.That(rig.Logged(34)).IsTrue().Because("event 34 says no earlier check is recorded");
        await Assert.That(File.Exists(Path.Combine(scratch.Path, UpdateCheckStampFile.FileName))).IsTrue();

        // Three minutes on, the background goes down and a new one starts.
        rig.Clock.Advance(TimeSpan.FromMinutes(3));
        first.Dispose();

        // A record that a virus scanner holds counts as unreadable after two seconds, and then a check runs at once.
        await KeptOnRed.WaitUntilOthersLetGoAsync(scratch.Path);
        _ = await rig.StartAsync();

        await Assert.That(rig.Client.Checks)
            .IsEqualTo(1)
            .Because("the record says the last check began three minutes ago, inside the interval");
        await Assert.That(rig.Logged(38)).IsTrue().Because("event 38 names the last check and when the next one runs");

        // One tick short of the interval since the first check: still one.
        rig.Clock.Advance(BackgroundUpdates.CheckInterval - TimeSpan.FromMinutes(3) - OneTick);

        await Assert.That(rig.Client.Checks).IsEqualTo(1);

        // And at it, exactly one more.
        rig.Clock.Advance(OneTick);

        await rig.Client.ChecksReachAsync(2);
        await Assert.That(rig.Client.Checks).IsEqualTo(2);
    }

    [Test]
    public async Task ACheckRunsAtOnceWhenTheRecordIsUnreadableOldOrAheadAndTheLogSaysWhich()
    {
        using var scratch = await ScratchDirectory.CreateAsync("update-stamp-cases");
        var record = Path.Combine(scratch.Path, UpdateCheckStampFile.FileName);

        // Unreadable.
        await recordedAsync("not a time\n");

        using (var rig = new BackgroundUpdateRig { Stamp = UpdateCheckStampFile.In(scratch.Path) })
        {
            _ = await rig.StartAsync();

            await rig.Client.ChecksReachAsync(1);
            await Assert.That(rig.Client.Checks).IsEqualTo(1);
            await Assert.That(rig.Logged(35)).IsTrue().Because("event 35 says the record could not be read");
            await Assert.That(rig.Log.Logged("not a time")).IsTrue().Because("the line quotes what the record held");
        }

        // Older than the interval.
        using (var rig = new BackgroundUpdateRig { Stamp = UpdateCheckStampFile.In(scratch.Path) })
        {
            var old = rig.Clock.GetUtcNow() - BackgroundUpdates.CheckInterval - TimeSpan.FromMinutes(1);
            await recordedAsync(old.ToString("O", CultureInfo.InvariantCulture));

            _ = await rig.StartAsync();

            await rig.Client.ChecksReachAsync(1);
            await Assert.That(rig.Client.Checks).IsEqualTo(1);
            await Assert.That(rig.Logged(37)).IsTrue().Because("event 37 says the last check is older than the interval");
        }

        // Later than now, as after the clock was set back.
        using (var rig = new BackgroundUpdateRig { Stamp = UpdateCheckStampFile.In(scratch.Path) })
        {
            var ahead = rig.Clock.GetUtcNow() + TimeSpan.FromHours(1);
            await recordedAsync(ahead.ToString("O", CultureInfo.InvariantCulture));

            _ = await rig.StartAsync();

            await rig.Client.ChecksReachAsync(1);
            await Assert.That(rig.Client.Checks).IsEqualTo(1);
            await Assert.That(rig.Logged(36)).IsTrue().Because("event 36 says the record names a time later than now");
        }

        // The control: a record inside the interval does hold the check back.
        using (var rig = new BackgroundUpdateRig { Stamp = UpdateCheckStampFile.In(scratch.Path) })
        {
            var recent = rig.Clock.GetUtcNow() - TimeSpan.FromMinutes(1);
            await recordedAsync(recent.ToString("O", CultureInfo.InvariantCulture));

            _ = await rig.StartAsync();

            await Assert.That(rig.Client.Checks).IsEqualTo(0);
        }

        // A virus scanner can hold a file that was just written: before the next write of it, and before it is read.
        async Task recordedAsync(string text)
        {
            await KeptOnRed.WaitUntilOthersLetGoAsync(scratch.Path);
            await File.WriteAllTextAsync(record, text);
            await KeptOnRed.WaitUntilOthersLetGoAsync(scratch.Path);
        }
    }

    /// <summary>A clock that Windows sets back during a check does not put the next check off by as much.</summary>
    [Test]
    public async Task AClockSetBackDuringACheckDoesNotPutOffTheNextOne()
    {
        using var rig = new BackgroundUpdateRig();

        rig.Client.DuringACheck = () =>
        {
            rig.Client.DuringACheck = null;
            rig.Clock.SetTheWallClock(-TimeSpan.FromDays(365));
        };

        _ = await rig.StartAsync();

        await Assert.That(rig.Client.Checks).IsEqualTo(1);

        rig.Clock.Advance(BackgroundUpdates.CheckInterval);

        await Assert.That(rig.Client.Checks).IsEqualTo(2);
    }

    /// <summary>
    /// "Install now" for a version whose package the download of a newer one has just replaced installs nothing
    /// and closes nothing.
    /// </summary>
    /// <remarks>
    /// The page asks at the last moment before the core holds the newer version: when the log says that its package is
    /// staged.
    /// </remarks>
    [Test]
    public async Task InstallNowForAVersionThatANewerDownloadReplacedClosesNothing()
    {
        using var rig = new BackgroundUpdateRig();

        rig.Client.StagedCandidate = BackgroundUpdateRig.Candidate("1.2.0");
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.3.0");
        rig.Sessions.Open(@"C:\work\one", "reads the docs", visible: false, closesAt: rig.Clock.GetUtcNow() + TimeSpan.FromMinutes(7));

        var updates = rig.Build();
        var asked = new List<Task<string?>>();

        rig.Log.Written = record =>
        {
            if (record.EventId.Id is 47 && asked.Count is 0)
            {
                asked.Add(updates.InstallNowAsync("1.2.0", CancellationToken.None));
            }
        };

        await updates.StartAsync();
        rig.Settle();

        await Assert.That(asked.Count).IsEqualTo(1).Because("event 47 says that the newer package is staged");
        await Assert.That(await asked[0]).IsNotNull();
        await Assert.That(rig.EventsStartingWith("close sessions")).IsEmpty();
        await Assert.That(rig.EventsStartingWith("apply")).IsEmpty();
        await Assert.That(updates.ReadCountdown().Version).IsEqualTo("1.3.0");
        await Assert.That(updates.ReadCountdown().State).IsEqualTo(UpdateHoldState.Held);
    }

    [Test]
    public async Task APreReleaseBuildChecksAFolderAndNeverAUrl()
    {
        const string PreRelease = "1.2.0-alpha.0.3";
        var url = UpdateSource.Read(ReleaseLayout.TestPackId, [UpdateSource.Argument, "https://example.invalid/browserai"]);

        using (var rig = new BackgroundUpdateRig { Install = new UpdateInstall(true, BackgroundUpdateRig.PackId, PreRelease) })
        {
            _ = await rig.StartAsync();

            await Assert.That(rig.Client.Checks).IsEqualTo(1).Because("a pre-release build checks a folder source (H2)");
        }

        using (var rig = new BackgroundUpdateRig { Install = new UpdateInstall(true, BackgroundUpdateRig.PackId, PreRelease), Source = url })
        {
            _ = await rig.StartAsync();
            rig.Clock.Advance(BackgroundUpdates.CheckInterval * 3);

            await Assert.That(rig.Client.Checks).IsEqualTo(0).Because("a pre-release build never checks a URL");
            await Assert.That(rig.ClientsBuilt).IsEqualTo(0);
            await Assert.That(rig.Logged(33)).IsTrue().Because("event 33 says why it never checks");
        }

        using (var rig = new BackgroundUpdateRig { Source = url })
        {
            _ = await rig.StartAsync();

            await Assert.That(rig.Client.Checks).IsEqualTo(1).Because("a release build checks the same URL");
        }
    }

    /// <summary>
    /// The time is that of an earlier run's record before this run checks, and that of this run's own check
    /// afterwards. It comes from memory, so the page can ask on every draw.
    /// </summary>
    [Test]
    public async Task TheWatchSaysWhereUpdatesComeFromAndWhenTheLastCheckBegan()
    {
        using (var rig = new BackgroundUpdateRig())
        {
            var earlier = rig.Clock.GetUtcNow() - TimeSpan.FromMinutes(3);

            ((MemoryCheckStamp)rig.Stamp).Reading = new UpdateCheckStampReading(earlier, null);

            var updates = await rig.StartAsync();
            var watch = updates.Watch();

            await Assert.That(rig.Client.Checks).IsEqualTo(0).Because("the record is inside the interval");
            await Assert.That(watch.Checks).IsEqualTo(UpdateChecks.Checking);
            await Assert.That(watch.Source).IsEqualTo(UpdateSourceKind.Folder);
            await Assert.That(watch.Location).IsEqualTo(@"C:\BrowserAI-feed");
            await Assert.That(watch.LastCheck).IsEqualTo(earlier);

            // To the moment the interval since that record runs out, when this run checks.
            rig.Clock.Advance(BackgroundUpdates.CheckInterval - TimeSpan.FromMinutes(3));

            await Assert.That(rig.Client.Checks).IsEqualTo(1);
            await Assert.That(updates.Watch().LastCheck).IsEqualTo(earlier + BackgroundUpdates.CheckInterval);
        }

        using (var rig = new BackgroundUpdateRig { Source = UpdateSource.Read(ReleaseLayout.TestPackId, []) })
        {
            var watch = (await rig.StartAsync()).Watch();

            await Assert.That(watch.Source).IsEqualTo(UpdateSourceKind.GitHubReleases);
            await Assert.That(watch.Location).IsNull();
            await Assert.That(watch.LastCheck).IsEqualTo(rig.Clock.GetUtcNow()).Because("no record, so it checked at once");
        }

        using (var rig = new BackgroundUpdateRig { Source = UpdateSource.Read(ReleaseLayout.TestPackId, [UpdateSource.Argument, "https://example.invalid/browserai"]) })
        {
            var watch = (await rig.StartAsync()).Watch();

            await Assert.That(watch.Source).IsEqualTo(UpdateSourceKind.Url);
            await Assert.That(watch.Location).IsEqualTo("https://example.invalid/browserai");
        }

        using (var rig = new BackgroundUpdateRig { Install = new UpdateInstall(false, null, "1.1.0") })
        {
            await Assert.That((await rig.StartAsync()).Watch().Checks).IsEqualTo(UpdateChecks.NotInstalled);
        }

        using (var rig = new BackgroundUpdateRig { Source = UpdateSource.Read(ReleaseLayout.TestPackId, [UpdateSource.Argument, "feed"]) })
        {
            var watch = (await rig.StartAsync()).Watch();

            await Assert.That(watch.Checks).IsEqualTo(UpdateChecks.SourceRefused);
            await Assert.That(watch.Source).IsEqualTo(UpdateSourceKind.None);
            await Assert.That(watch.Refusal).Contains("'feed'");
        }

        using (var rig = new BackgroundUpdateRig
        {
            Install = new UpdateInstall(true, BackgroundUpdateRig.PackId, "1.2.0-alpha.0.3"),
            Source = UpdateSource.Read(ReleaseLayout.TestPackId, [UpdateSource.Argument, "https://example.invalid/browserai"]),
        })
        {
            await Assert.That((await rig.StartAsync()).Watch().Checks).IsEqualTo(UpdateChecks.PreReleaseUrl);
        }
    }

    [Test]
    public async Task ABuildThatIsNotInstalledNeverChecks()
    {
        using var rig = new BackgroundUpdateRig { Install = new UpdateInstall(false, null, "1.1.0") };
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");
        rig.Client.StagedCandidate = BackgroundUpdateRig.Candidate("1.2.0");

        var updates = await rig.StartAsync();
        rig.Clock.Advance(BackgroundUpdates.CheckInterval * 3);

        await Assert.That(rig.Client.Checks).IsEqualTo(0);
        await Assert.That(rig.ClientsBuilt).IsEqualTo(0);
        await Assert.That(rig.EventsStartingWith("toast")).IsEmpty();
        await Assert.That((await updates.ReadAsync()).State).IsEqualTo(UpdateHoldState.None);
        await Assert.That(rig.Logged(31)).IsTrue().Because("event 31 says this build is not installed");
    }

    // The pack-id check.

    /// <summary>
    /// Velopack 1.2.161 picks the newest full package without looking at its pack id, so a folder that also holds
    /// another pack would otherwise offer that one.
    /// </summary>
    [Test]
    public async Task APackageOfAnotherPackIsNeverDownloadedOrHeld()
    {
        using var rig = new BackgroundUpdateRig();
        rig.Relays.Connect(BusyRelay(rig, "a"));
        rig.Client.Offer = BackgroundUpdateRig.Candidate("9.9.9", BackgroundUpdateRig.OtherPackId);
        rig.Client.StagedCandidate = BackgroundUpdateRig.Candidate("9.9.8", BackgroundUpdateRig.OtherPackId);

        var updates = await rig.StartAsync();

        await Assert.That(rig.Client.Checks).IsEqualTo(1);
        await Assert.That(rig.Client.Downloads).IsEqualTo(0);
        await Assert.That(rig.EventsStartingWith("toast ready")).IsEmpty();
        await Assert.That((await updates.ReadAsync()).State).IsEqualTo(UpdateHoldState.None);
        await Assert.That(rig.Logged(43)).IsTrue().Because("event 43 names both pack ids");

        // A candidate that names no pack is refused too.
        rig.Client.Offer = BackgroundUpdateRig.Candidate("9.9.9", packId: null);
        rig.Clock.Advance(BackgroundUpdates.CheckInterval);

        await Assert.That(rig.Client.Checks).IsEqualTo(2);
        await Assert.That(rig.Client.Downloads).IsEqualTo(0);

        // The control: the same version under the installed pack is downloaded and held.
        rig.Client.Offer = BackgroundUpdateRig.Candidate("9.9.9");
        rig.Clock.Advance(BackgroundUpdates.CheckInterval);

        await Assert.That(rig.Client.Downloads).IsEqualTo(1);
        await Assert.That((await updates.ReadAsync()).State).IsEqualTo(UpdateHoldState.Held);
    }

    // A pass that does not go to plan.

    /// <summary>
    /// Velopack's own check takes no token, so the core bounds it by waiting and not by cancelling. The budget is
    /// longer than <see cref="BackgroundUpdates.CheckInterval"/>, so the next check is due when it runs out.
    /// </summary>
    [Test]
    public async Task ACheckThatNeverAnswersEndsAtItsBudgetAndTheNextCheckRuns()
    {
        using var rig = new BackgroundUpdateRig();
        rig.Client.CheckHangs = true;

        _ = await rig.StartAsync();

        await Assert.That(rig.Client.Checks).IsEqualTo(1);

        rig.Clock.Advance(UpdateBudgets.CheckBudget - OneTick);

        await Assert.That(rig.Logged(65)).IsFalse().Because("the check still has a tick of its budget left");
        await Assert.That(rig.Client.Checks).IsEqualTo(1);

        rig.Client.CheckHangs = false;
        rig.Clock.Advance(OneTick);
        rig.Settle();

        await Assert.That(rig.Logged(65)).IsTrue().Because("event 65 says the check outlived its budget");
        await Assert.That(rig.Logged(64)).IsFalse().Because("a check that ran out of time is not a pass that failed");
        await Assert.That(rig.Client.Checks).IsEqualTo(2).Because("the next check was due ten minutes after the first began");
    }

    [Test]
    public async Task AFeedThatThrowsCostsThatPassAndTheNextCheckRunsAtItsTime()
    {
        using var rig = new BackgroundUpdateRig();
        rig.Relays.Connect(BusyRelay(rig, "a"));
        rig.Client.CheckFailure = new HttpRequestException("the feed is down");

        var updates = await rig.StartAsync();

        await Assert.That(rig.Client.Checks).IsEqualTo(1);
        await Assert.That(rig.Logged(64)).IsTrue().Because("event 64 says the pass failed and when the next one runs");

        rig.Client.CheckFailure = null;
        rig.Clock.Advance(BackgroundUpdates.CheckInterval - OneTick);

        await Assert.That(rig.Client.Checks).IsEqualTo(1);

        rig.Clock.Advance(OneTick);

        await Assert.That(rig.Client.Checks).IsEqualTo(2);

        // Nothing was on offer: no download, no toast, nothing held.
        await Assert.That(rig.Logged(41)).IsTrue().Because("event 41 says nothing is available");
        await Assert.That(rig.Client.Downloads).IsEqualTo(0);
        await Assert.That(rig.EventsStartingWith("toast")).IsEmpty();
        await Assert.That((await updates.ReadAsync()).State).IsEqualTo(UpdateHoldState.None);
    }

    /// <summary>A stall bound that progress did not push back would be a bound on the whole download.</summary>
    [Test]
    public async Task ADownloadThatKeepsMovingOutlivesTheStallBudgetAndOneThatStopsIsAbandonedAtIt()
    {
        using (var rig = new BackgroundUpdateRig())
        {
            rig.Relays.Connect(BusyRelay(rig, "a"));
            rig.Client.Offer = BackgroundUpdateRig.Candidate("9.9.9");
            rig.Client.DownloadWaits = true;

            var updates = await rig.StartAsync();

            await Assert.That(rig.Client.Downloads).IsEqualTo(1);

            // Five reports, each a tick inside the stall budget of the one before.
            for (var step = 1; step <= 5; step++)
            {
                rig.Clock.Advance(UpdateBudgets.StallBudget - OneTick);
                rig.Client.ReportProgress(step * 10);
            }

            rig.Client.FinishDownload();
            rig.Settle();

            await Assert.That(rig.Logged(48)).IsFalse().Because("a download that moves is never a stall, " + string.Join(" | ", rig.Events));
            await Assert.That((await updates.ReadAsync()).State).IsEqualTo(UpdateHoldState.Held);
        }

        using (var rig = new BackgroundUpdateRig())
        {
            rig.Relays.Connect(BusyRelay(rig, "a"));
            rig.Client.Offer = BackgroundUpdateRig.Candidate("9.9.9");
            rig.Client.DownloadWaits = true;

            var updates = await rig.StartAsync();

            rig.Client.ReportProgress(10);
            rig.Clock.Advance(UpdateBudgets.StallBudget - OneTick);

            await Assert.That(rig.Logged(48)).IsFalse();

            rig.Clock.Advance(OneTick);
            rig.Settle();

            await Assert.That(rig.Logged(48)).IsTrue().Because("event 48 says the download was abandoned and why");
            await Assert.That((await updates.ReadAsync()).State).IsEqualTo(UpdateHoldState.None);
        }
    }

    /// <summary>A download that never stops moving is abandoned all the same once its whole time is over.</summary>
    [Test]
    public async Task ADownloadThatKeepsMovingIsAbandonedAtItsAbsoluteBudget()
    {
        using var rig = new BackgroundUpdateRig();
        rig.Relays.Connect(BusyRelay(rig, "a"));
        rig.Client.Offer = BackgroundUpdateRig.Candidate("9.9.9");
        rig.Client.DownloadWaits = true;

        var updates = await rig.StartAsync();
        var step = UpdateBudgets.StallBudget / 2;
        var left = UpdateBudgets.AbsoluteBudget - OneTick;

        // A report every half of the stall budget, up to a tick before the end.
        while (left > TimeSpan.Zero)
        {
            var next = left < step ? left : step;

            rig.Clock.Advance(next);
            rig.Client.ReportProgress(1);
            left -= next;
        }

        await Assert.That(rig.Logged(48)).IsFalse().Because("the download still has a tick of its whole time left");

        rig.Clock.Advance(OneTick);
        rig.Settle();

        await Assert.That(rig.Log.Logged("its absolute budget ran out")).IsTrue().Because("event 48 says which of the two bounds ended it");
        await Assert.That(rig.Log.Logged("it made no progress")).IsFalse();
        await Assert.That((await updates.ReadAsync()).State).IsEqualTo(UpdateHoldState.None);
    }

    [Test]
    public async Task AStopDuringACheckAbandonsThePassQuietly()
    {
        using var rig = new BackgroundUpdateRig();
        rig.Client.CheckHangs = true;

        var updates = await rig.StartAsync();

        await Assert.That(rig.Client.Checks).IsEqualTo(1);

        updates.Dispose();
        rig.Settle();

        await Assert.That(rig.Logged(64)).IsFalse().Because("a stop is not a pass that failed");
        await Assert.That(rig.Logged(65)).IsFalse();

        rig.Clock.Advance(UpdateBudgets.CheckBudget + BackgroundUpdates.CheckInterval);

        await Assert.That(rig.Client.Checks).IsEqualTo(1).Because("nothing checks after the stop");
    }

    // What holds an update.

    [Test]
    public async Task TheReadyToastIsRaisedOncePerVersion()
    {
        using var rig = new BackgroundUpdateRig();
        rig.Relays.Connect(BusyRelay(rig, "a"));
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");

        _ = await rig.StartAsync();

        await Assert.That(Joined(rig.EventsStartingWith("toast ready"))).IsEqualTo("toast ready 1.2.0");

        // 1.2.1 is offered and its download fails: what is on disk is still 1.2.0, and holding it again raises
        // nothing.
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.1");
        rig.Client.DownloadFailure = new IOException("the scripted download failed");
        rig.Clock.Advance(BackgroundUpdates.CheckInterval);

        await Assert.That(rig.Client.Downloads).IsEqualTo(2);
        await Assert.That(Joined(rig.EventsStartingWith("toast ready"))).IsEqualTo("toast ready 1.2.0");

        // The next check downloads it, and 1.2.1 gets its own toast.
        rig.Client.DownloadFailure = null;
        rig.Clock.Advance(BackgroundUpdates.CheckInterval);

        await Assert.That(Joined(rig.EventsStartingWith("toast ready"))).IsEqualTo("toast ready 1.2.0|toast ready 1.2.1");
        await Assert.That(rig.EventsStartingWith("ask")).IsEmpty().Because("the busy relay held the update the whole time");
    }

    /// <summary>A session an agent set never to close holds the update for good.</summary>
    [Test]
    public async Task ASessionHoldsTheUpdateUntilItsCountdownRunsOut()
    {
        using (var rig = new BackgroundUpdateRig())
        {
            var closesAt = rig.Clock.GetUtcNow() + TimeSpan.FromMinutes(4);
            rig.Sessions.Open(@"C:\work\hidden", "reads the docs", visible: false, closesAt: closesAt, browserIsOpen: false);
            rig.Relays.Connect(QuietRelay(rig, "a"));
            rig.Relays.Answer = _ => Yes(rig);
            rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");

            _ = await rig.StartAsync();

            await Assert.That(rig.EventsStartingWith("ask")).IsEmpty().Because("the session's countdown runs");

            rig.Clock.Advance(closesAt - rig.Clock.GetUtcNow() - OneTick);

            await Assert.That(rig.EventsStartingWith("ask")).IsEmpty().Because("one tick short of the session's countdown");

            rig.Clock.Advance(OneTick);

            await Assert.That(Joined(rig.EventsStartingWith("ask"))).IsEqualTo("ask a 1.2.0");
            await Assert.That(rig.IndexOf("apply 1.2.0 with [--after-update 1.2.0]")).IsGreaterThanOrEqualTo(0);
        }

        using (var rig = new BackgroundUpdateRig())
        {
            rig.Sessions.Open(@"C:\work\kept", null, visible: true, closesAt: null);
            rig.Relays.Answer = _ => Yes(rig);
            rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");

            var updates = await rig.StartAsync();
            rig.Clock.Advance(BackgroundUpdates.CheckInterval * 6);

            await Assert.That(rig.EventsStartingWith("apply")).IsEmpty().Because("a session set never to close holds the update for good");
            await Assert.That((await updates.ReadAsync()).State).IsEqualTo(UpdateHoldState.Held);
        }
    }

    /// <summary>
    /// The timer that asks a browser whether the person used it in its last seconds can be late on a busy PC. Until the
    /// session has decided, an open browser holds the update, however far past its countdown it is.
    /// </summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AnOpenBrowserHoldsTheUpdatePastItsCountdownUntilItsSessionHasDecided(bool visible)
    {
        const string Directory = @"C:\work\in-use";

        using var rig = new BackgroundUpdateRig();
        var period = TimeSpan.FromMinutes(4);

        rig.Sessions.Open(Directory, "fills in a form", visible, closesAt: rig.Clock.GetUtcNow() + period);
        rig.Relays.Answer = _ => Yes(rig);
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");

        var updates = await rig.StartAsync();

        rig.Clock.Advance(period);
        await Assert.That(rig.EventsStartingWith("apply")).IsEmpty().Because("the session has not decided yet, and the install would end its browser");

        // The checks that come meanwhile change nothing.
        rig.Clock.Advance(BackgroundUpdates.CheckInterval * 2);
        await Assert.That(rig.EventsStartingWith("apply")).IsEmpty();
        await Assert.That((await updates.ReadAsync()).State).IsEqualTo(UpdateHoldState.Held);

        // It closes, and that wakes the core.
        rig.Sessions.Closed(Directory);
        updates.Changed();
        rig.Settle();

        await Assert.That(rig.EventsStartingWith("apply").Count).IsEqualTo(1);
    }

    [Test]
    public async Task AQuietRelayDoesNotHoldTheUpdateAndOneWithACallInFlightDoes()
    {
        using var rig = new BackgroundUpdateRig();
        rig.Relays.Connect(QuietRelay(rig, "quiet"));
        rig.Relays.Connect(QuietRelay(rig, "busy") with { CallInFlight = true });
        rig.Relays.Answer = _ => Yes(rig);
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");

        var updates = await rig.StartAsync();
        rig.Clock.Advance(BackgroundUpdates.CheckInterval * 2);

        await Assert.That(rig.EventsStartingWith("ask")).IsEmpty().Because("a call is in flight on the busy relay");
        await Assert.That((await updates.ReadAsync()).State).IsEqualTo(UpdateHoldState.Held);

        // The call ends and the background says so: nothing holds, so both are asked and the update installs.
        rig.Relays.Connect(QuietRelay(rig, "busy"));
        updates.Changed();
        rig.Settle();

        await Assert.That(rig.EventsStartingWith("ask").Count).IsEqualTo(2);
        await Assert.That(rig.IndexOf("apply 1.2.0 with [--after-update 1.2.0]")).IsGreaterThanOrEqualTo(0);
    }

    /// <summary>
    /// A call whose app has gone holds the update until it is done, and the notification says what it waits for. A
    /// person's <i>Install now</i> waits for no call.
    /// </summary>
    /// <param name="aPersonInstallsIt">Whether a person installs the update while the call runs.</param>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ACallThatNoRelaySpeaksForHoldsTheUpdateAndNotInstallNow(bool aPersonInstallsIt)
    {
        using var rig = new BackgroundUpdateRig();
        var calls = 1;

        rig.Sessions.CallsThatRun = () => calls;
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");

        var updates = await rig.StartAsync();
        rig.Clock.Advance(BackgroundUpdates.CheckInterval * 2);

        await Assert.That(rig.EventsStartingWith("apply")).IsEmpty().Because("a call still runs");

        var now = rig.Clock.GetUtcNow();
        var held = await updates.ReadAsync();
        var (said, _) = UpdateToastContent.ReadyData(held, now, TimeZoneInfo.Utc, default);

        await Assert.That(held.State).IsEqualTo(UpdateHoldState.Held);
        await Assert.That(held.WaitAt(now)).IsEqualTo(new UpdateWaitReading(UpdateWait.CallRunning, null));
        await Assert.That(said[UpdateToastContent.HoldersField]).IsEqualTo("A call of an agent that has gone");

        if (aPersonInstallsIt)
        {
            await Assert.That(await updates.InstallNowAsync("1.2.0", CancellationToken.None)).IsNull();
        }
        else
        {
            calls = 0;
            updates.Changed();
            rig.Settle();
        }

        await Assert.That(rig.EventsStartingWith("apply").Count).IsEqualTo(1);
    }

    /// <summary>
    /// An app that connects, starts a long call and leaves, all of it between the look at what runs and the moment from
    /// which no app is taken: that call holds the update as any other does.
    /// </summary>
    /// <param name="anotherAgreed">Whether another app was asked and said yes, or there was nobody to ask.</param>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ACallThatBeginsRightBeforeAnInstallHoldsTheUpdate(bool anotherAgreed)
    {
        using var rig = new BackgroundUpdateRig();
        var calls = 0;

        if (anotherAgreed)
        {
            rig.Relays.Connect(QuietRelay(rig, "a"));
        }

        rig.Sessions.CallsThatRun = () => calls;
        rig.Relays.Answer = _ => Yes(rig);
        rig.Relays.BeforeItCloses = () =>
        {
            calls = 1;
            rig.Relays.BeforeItCloses = null;
        };
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");

        var updates = await rig.StartAsync();

        // The background says so of an app that has gone.
        updates.Changed();
        rig.Settle();

        await Assert.That(calls).IsEqualTo(1).Because("the control: the install was about to begin");
        await Assert.That(rig.EventsStartingWith("end relays")).IsEmpty();
        await Assert.That(rig.EventsStartingWith("apply")).IsEmpty();
        await Assert.That(rig.Relays.ClosedToNewcomers).IsFalse();
        await Assert.That((await updates.ReadAsync()).State).IsEqualTo(UpdateHoldState.Held);

        calls = 0;
        updates.Changed();
        rig.Settle();

        await Assert.That(rig.EventsStartingWith("apply").Count).IsEqualTo(1);
    }

    /// <summary>An app whose greeting is being answered sends its first call at once, and nothing installs under that call.</summary>
    [Test]
    public async Task AnUpdateThatAsksNobodyWaitsForAnAppThatIsConnecting()
    {
        using var rig = new BackgroundUpdateRig();
        rig.Relays.Connecting = true;
        rig.Relays.Answer = _ => Yes(rig);
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");

        var updates = await rig.StartAsync();

        await Assert.That(rig.EventsStartingWith("end relays")).IsEmpty();
        await Assert.That(rig.EventsStartingWith("apply")).IsEmpty();
        await Assert.That((await updates.ReadAsync()).State).IsEqualTo(UpdateHoldState.Held);
        await Assert.That(rig.Relays.ClosedToNewcomers).IsFalse();

        // It has connected, and its first call runs.
        rig.Relays.Connecting = false;
        rig.Relays.Connect(QuietRelay(rig, "new") with { CallInFlight = true });
        updates.Changed();
        rig.Settle();

        await Assert.That(rig.EventsStartingWith("ask")).IsEmpty();
        await Assert.That(rig.EventsStartingWith("apply")).IsEmpty();

        // The call has ended: the app is asked, and only then does the update install.
        rig.Relays.Connect(QuietRelay(rig, "new"));
        updates.Changed();
        rig.Settle();

        await Assert.That(rig.IndexOf("ask new 1.2.0")).IsGreaterThanOrEqualTo(0);
        await Assert.That(rig.IndexOf("apply 1.2.0 with [--after-update 1.2.0]")).IsGreaterThan(rig.IndexOf("ask new 1.2.0"));
        await Assert.That(rig.Relays.ClosedToNewcomers).IsTrue();
    }

    [Test]
    public async Task AnAppThatConnectsAsTheLastOneAgreesCallsTheUpdateOff()
    {
        using var rig = new BackgroundUpdateRig();
        rig.Relays.Connect(QuietRelay(rig, "a"));
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");

        var updates = await rig.StartAsync();

        await Assert.That(rig.IndexOf("ask a 1.2.0")).IsGreaterThanOrEqualTo(0);

        rig.Relays.Connecting = true;
        _ = rig.Relays.AnswerLater("a", Yes(rig));
        rig.Settle();

        await Assert.That(rig.IndexOf("call off 1.2.0")).IsGreaterThanOrEqualTo(0);
        await Assert.That(rig.EventsStartingWith("apply")).IsEmpty();
        await Assert.That((await updates.ReadAsync()).State).IsEqualTo(UpdateHoldState.Held);
        await Assert.That(rig.Relays.ClosedToNewcomers).IsFalse();
    }

    // The two-phase agreement.

    /// <summary>
    /// The order: every relay ends, the package goes to <c>Update.exe</c>, the background is asked to exit. An
    /// update that never waited raises no toast; the start after it raises the installed one.
    /// </summary>
    [Test]
    public async Task WhenEveryRelaySaysYesTheUpdateInstallsWithTheRestartArguments()
    {
        using var rig = new BackgroundUpdateRig();
        rig.Relays.Connect(QuietRelay(rig, "a"));
        rig.Relays.Connect(QuietRelay(rig, "b"));
        rig.Relays.Answer = _ => Yes(rig);
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");

        var updates = await rig.StartAsync();

        var askA = rig.IndexOf("ask a 1.2.0");
        var askB = rig.IndexOf("ask b 1.2.0");
        var ended = rig.IndexOf("end relays 1.2.0");
        var applied = rig.IndexOf("apply 1.2.0 with [--after-update 1.2.0]");
        var exited = rig.IndexOf("exit");

        await Assert.That(applied).IsGreaterThanOrEqualTo(0).Because(string.Join(" | ", rig.Events));
        await Assert.That(askA).IsGreaterThanOrEqualTo(0);
        await Assert.That(askB).IsGreaterThanOrEqualTo(0);
        await Assert.That(ended).IsGreaterThan(Math.Max(askA, askB));
        await Assert.That(applied).IsGreaterThan(ended);
        await Assert.That(exited).IsGreaterThan(applied);
        await Assert.That(rig.EventsStartingWith("toast")).IsEmpty().Because("an update every relay agreed to at once raised a toast");

        await Assert.That(rig.EventsStartingWith("call off")).IsEmpty();
        await Assert.That(rig.EventsStartingWith("end relays now")).IsEmpty();
        await Assert.That(rig.ExitRequests).IsEqualTo(1);
        await Assert.That((await updates.ReadAsync()).State).IsEqualTo(UpdateHoldState.Installing);
    }

    /// <summary>Nobody is asked again before the countdown that the no carried has run out.</summary>
    [Test]
    public async Task OneNoCallsTheUpdateOffForEveryRelayAndNothingEnds()
    {
        using var rig = new BackgroundUpdateRig();
        var busyUntil = rig.Clock.GetUtcNow() + TimeSpan.FromMinutes(5);
        rig.Relays.Connect(QuietRelay(rig, "a"));
        rig.Relays.Connect(QuietRelay(rig, "b"));
        rig.Relays.Answer = relay => relay is "b" ? new RelayReadiness(false, busyUntil, false) : Yes(rig);
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");

        var updates = await rig.StartAsync();

        await Assert.That(Joined(rig.EventsStartingWith("call off"))).IsEqualTo("call off 1.2.0");
        await AssertNothingEnded(rig);
        await Assert.That((await updates.ReadAsync()).State).IsEqualTo(UpdateHoldState.Held);
        await Assert.That(rig.Logged(53)).IsTrue().Because("event 53 says what called it off");

        // Called off, it waits, and only now does the ready toast go up.
        await Assert.That(Joined(rig.EventsStartingWith("toast ready"))).IsEqualTo("toast ready 1.2.0");
        await Assert.That(rig.IndexOf("toast ready 1.2.0")).IsGreaterThan(rig.IndexOf("call off 1.2.0"));

        // Not asked again one tick before the countdown that b's no carried.
        rig.Clock.Advance(busyUntil - rig.Clock.GetUtcNow() - OneTick);

        await Assert.That(rig.EventsStartingWith("ask").Count).IsEqualTo(2);

        // At it, everyone is asked again; this time b says yes and the update installs.
        rig.Relays.Answer = _ => Yes(rig);
        rig.Clock.Advance(OneTick);

        await Assert.That(rig.EventsStartingWith("ask").Count).IsEqualTo(4);
        await Assert.That(rig.IndexOf("apply 1.2.0 with [--after-update 1.2.0]")).IsGreaterThanOrEqualTo(0);
    }

    /// <summary>A clock that Windows sets back after a relay said no does not put the next question off by as much.</summary>
    [Test]
    public async Task AClockSetBackAfterANoDoesNotPutOffTheNextQuestion()
    {
        using var rig = new BackgroundUpdateRig();
        rig.Relays.Connect(QuietRelay(rig, "a"));
        rig.Relays.Answer = _ => No(rig);
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");

        _ = await rig.StartAsync();

        await Assert.That(rig.EventsStartingWith("ask").Count).IsEqualTo(1);

        // The background keeps a relay's own countdown right, as AClockSetBackDoesNotMakeARelayHoldAnUpdateLonger holds.
        rig.Clock.SetTheWallClock(TimeSpan.FromHours(-1));
        rig.Relays.Connect(QuietRelay(rig, "a"));
        rig.Relays.Answer = _ => Yes(rig);
        rig.Clock.Advance(TimeSpan.FromMinutes(10));

        await Assert.That(rig.EventsStartingWith("ask").Count).IsEqualTo(2);
        await Assert.That(rig.IndexOf("apply 1.2.0 with [--after-update 1.2.0]")).IsGreaterThanOrEqualTo(0);
    }

    [Test]
    public async Task AMissingAnswerCallsTheUpdateOffAndNothingEnds()
    {
        using var rig = new BackgroundUpdateRig();
        rig.Relays.Connect(QuietRelay(rig, "a"));
        rig.Relays.Connect(QuietRelay(rig, "b"));
        rig.Relays.Answer = relay => relay is "a" ? Yes(rig) : null;
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");

        var updates = await rig.StartAsync();

        await Assert.That(rig.EventsStartingWith("ask").Count).IsEqualTo(2);
        await Assert.That(rig.EventsStartingWith("call off")).IsEmpty();

        rig.Clock.Advance(BackgroundUpdates.ReadyToEndBound - OneTick);

        await Assert.That(rig.EventsStartingWith("call off")).IsEmpty().Because("one tick short of the bound");

        rig.Clock.Advance(OneTick);

        await Assert.That(Joined(rig.EventsStartingWith("call off"))).IsEqualTo("call off 1.2.0");
        await AssertNothingEnded(rig);

        // Nobody answered for b, so the update waits, and only now does the ready toast go up.
        await Assert.That(Joined(rig.EventsStartingWith("toast ready"))).IsEqualTo("toast ready 1.2.0");
        await Assert.That(rig.IndexOf("toast ready 1.2.0")).IsGreaterThan(rig.IndexOf("call off 1.2.0"));

        // The late yes is not read.
        _ = rig.Relays.AnswerLater("b", Yes(rig));
        rig.Settle();

        await AssertNothingEnded(rig);

        // Nothing holds the update now, and both are asked again at the next check. The page says so, and the
        // notification gives no moment.
        await Assert.That(updates.ReadCountdown().WaitAt(rig.Clock.GetUtcNow()).Wait).IsEqualTo(UpdateWait.NothingHolds);
        await Assert.That(UpdateToastContent.ReadyData(updates.ReadCountdown(), rig.Clock.GetUtcNow(), TimeZoneInfo.Utc, default).Values[UpdateToastContent.WhenField]).IsEqualTo("no countdown");
        await Assert.That(rig.EventsStartingWith("ask").Count).IsEqualTo(2);

        rig.Clock.Advance(BackgroundUpdates.CheckInterval - BackgroundUpdates.ReadyToEndBound);
        rig.Settle();

        await Assert.That(rig.EventsStartingWith("ask").Count).IsEqualTo(4);
    }

    /// <summary>
    /// The withdrawal can arrive before the relay's new countdown does. The core then asks again at once, and
    /// that question is called off in turn; a yes that arrives after that must not install anything.
    /// </summary>
    [Test]
    public async Task ARelayThatWithdrawsItsYesCallsTheUpdateOff()
    {
        using var rig = new BackgroundUpdateRig();
        rig.Relays.Connect(QuietRelay(rig, "a"));
        rig.Relays.Connect(QuietRelay(rig, "b"));
        rig.Relays.Answer = relay => relay is "a" ? Yes(rig) : null;
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");

        var updates = await rig.StartAsync();

        await Assert.That(rig.EventsStartingWith("call off")).IsEmpty().Because("b has not answered yet");

        // a's client sends a message: a withdraws its yes, and from now on says no.
        rig.Relays.Answer = relay => relay is "a" ? No(rig) : null;
        updates.RelayWithdrew("a");
        rig.Settle();

        await Assert.That(rig.EventsStartingWith("call off").Count).IsGreaterThanOrEqualTo(1);
        await Assert.That(rig.IndexOf("call off 1.2.0")).IsGreaterThan(rig.IndexOf("ask b 1.2.0"));
        await AssertNothingEnded(rig);

        // b's yes arrives after the call off and installs nothing.
        _ = rig.Relays.AnswerLater("b", Yes(rig));
        rig.Settle();

        await AssertNothingEnded(rig);
    }

    /// <summary>
    /// A relay that connects and a session that begins to hold each call the question off. When both are there at
    /// once, the reason names the holder while the question is out, and the relay at the last look before the
    /// install.
    /// </summary>
    /// <param name="connects">Whether a relay connects that was not asked.</param>
    /// <param name="holds">Whether a session begins to hold.</param>
    /// <param name="answered">Whether every relay asked has said yes by then, so that the last look finds it.</param>
    /// <param name="why">The reason that the log gives.</param>
    [Test]
    [Arguments(true, false, false, "relay c connected while the question was out")]
    [Arguments(false, true, false, "1 session(s) and 0 relay(s) began to hold while the question was out")]
    [Arguments(true, true, false, "1 session(s) and 0 relay(s) began to hold while the question was out")]
    [Arguments(true, false, true, "relay c connected while the question was out")]
    [Arguments(false, true, true, "1 session(s) and 0 relay(s) began to hold while the question was out")]
    [Arguments(true, true, true, "relay c connected while the question was out")]
    public async Task ANewRelayAndAFreshHoldCallTheQuestionOffAndTheReasonNamesOneOfThem(bool connects, bool holds, bool answered, string why)
    {
        using var rig = new BackgroundUpdateRig();
        rig.Relays.Connect(QuietRelay(rig, "a"));
        rig.Relays.Connect(QuietRelay(rig, "b"));
        rig.Relays.Answer = relay => relay is "a" ? Yes(rig) : null;
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");

        var updates = await rig.StartAsync();

        await Assert.That(rig.EventsStartingWith("call off")).IsEmpty().Because("b has not answered yet");

        if (connects)
        {
            rig.Relays.Connect(QuietRelay(rig, "c"));
        }

        if (holds)
        {
            rig.Sessions.Open(@"C:\work", null, visible: false, closesAt: rig.Clock.GetUtcNow() + TimeSpan.FromMinutes(5));
        }

        if (answered)
        {
            // The core is not told of the change, so the look before the install is the first that meets it.
            await Assert.That(rig.Relays.AnswerLater("b", Yes(rig))).IsTrue();
        }
        else
        {
            updates.Changed();
        }

        rig.Settle();

        await Assert.That(Joined(rig.EventsStartingWith("call off"))).IsEqualTo("call off 1.2.0");
        await Assert.That(string.Join('|', rig.Log.Records.Where(record => record.EventId.Id is 53).Select(record => record.Message))).Contains(why);
        await Assert.That(rig.Log.Records.Count(record => record.EventId.Id is 53)).IsEqualTo(1);
        await AssertNothingEnded(rig);
    }

    /// <summary>
    /// What fails beside the update is a log line, and the update goes on: a toast, the record of the relays, the
    /// relays' end, the sessions' close, and the request to exit.
    /// </summary>
    [Test]
    public async Task WhatFailsBesideAnInstallIsALogLineAndTheUpdateIsHandedOver()
    {
        using var rig = new BackgroundUpdateRig();
        rig.Relays.Connect(BusyRelay(rig, "a"));
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");

        var updates = await rig.StartAsync(new FailingToasts());

        rig.Relays.EndFailure = new IOException("the relays' end");
        rig.Sessions.CloseFailure = new IOException("the sessions' close");
        rig.ExitFailure = new IOException("the exit");

        await Assert.That(await updates.InstallNowAsync("1.2.0", CancellationToken.None)).IsNull();

        await Assert.That(rig.IndexOf("apply 1.2.0 with [--after-update 1.2.0]")).IsGreaterThanOrEqualTo(0);
        await Assert.That(Failures(rig, 62)).IsEqualTo("the ready toast, the installed toast, the installing toast").Because("event 62 names the toast that failed");
        await Assert.That(Failures(rig, 63)).IsEqualTo("the relays' end, the sessions' close").Because("event 63 is a part of the background that failed");
        await Assert.That(Failures(rig, 67)).IsEqualTo("the exit");
        await Assert.That(rig.Log.Logged("Ending the relays")).IsTrue();
        await Assert.That(rig.Log.Logged("Closing the sessions")).IsTrue();
    }

    /// <summary>Relays that cannot be read cost the installed toast its line, and relays that take too long are not waited for.</summary>
    [Test]
    public async Task AnInstallGoesOnWithoutTheRelaysItCannotReadAndPastTheOnesThatDoNotEnd()
    {
        using var rig = new BackgroundUpdateRig();
        rig.Relays.Connect(BusyRelay(rig, "a"));
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");

        var updates = await rig.StartAsync();

        rig.Relays.ConnectedFailure = new IOException("the relays' list");
        rig.Relays.EndWaits = new TaskCompletionSource();

        var installing = updates.InstallNowAsync("1.2.0", CancellationToken.None);

        await Assert.That(Failures(rig, 63)).IsEqualTo("the relays' list");
        await Assert.That(rig.Log.Logged("Reading what the relays need for the installed toast")).IsTrue();
        await Assert.That(Joined(rig.EventsStartingWith("reconnects"))).IsEqualTo("reconnects 1.2.0 []");

        rig.Clock.Advance(BackgroundUpdates.ReadyToEndBound - OneTick);

        await Assert.That(rig.Logged(60)).IsFalse();

        rig.Clock.Advance(OneTick);
        await WaitUntilAsync(() => rig.Logged(60) && rig.IndexOf("close sessions") >= 0, "relays that did not end were waited for");

        await Assert.That(await installing.WaitAsync(TestDefaults.InProcessHang)).IsNull();
        await Assert.That(rig.IndexOf("apply 1.2.0 with [--after-update 1.2.0]")).IsGreaterThanOrEqualTo(0);
    }

    /// <summary>
    /// The hand-over ends BrowserAI and every browser with it, so it comes once every session is closed. When that does
    /// not end, nothing is installed, the answer names the sessions, and the button works again.
    /// </summary>
    [Test]
    public async Task InstallNowWaitsUntilEverySessionIsClosedAndInstallsNothingWhenThatDoesNotEnd()
    {
        using var rig = new BackgroundUpdateRig();

        rig.Sessions.Open(@"C:\work\saving", "fills in a form", visible: true, closesAt: null);
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");

        var updates = await rig.StartAsync();

        rig.Sessions.CloseWaits = new TaskCompletionSource();

        var installing = updates.InstallNowAsync("1.2.0", CancellationToken.None);

        await WaitUntilAsync(() => rig.IndexOf("close sessions") >= 0, "no session was closed");

        rig.Clock.Advance(UpdateBudgets.SessionsCloseBound - OneTick);

        await Assert.That(installing.IsCompleted).IsFalse();
        await Assert.That(rig.EventsStartingWith("apply")).IsEmpty().Because("the end of BrowserAI would end a browser that is still saving");

        rig.Clock.Advance(OneTick);

        await Assert.That(await installing.WaitAsync(TestDefaults.InProcessHang))
            .IsEqualTo(@"BrowserAI 1.2.0 was not installed, because not every session had closed after 15 minutes. Still closing: C:\work\saving. Press the button again: it installs once they are closed.");
        await Assert.That(rig.EventsStartingWith("apply")).IsEmpty();
        await Assert.That(rig.ExitRequests).IsEqualTo(0);
        await Assert.That(rig.Logged(61)).IsTrue();
        await Assert.That((await rig.Tries.ReadAsync()).Last).IsNull().Because("nothing was handed to the installer");
        await Assert.That(rig.Relays.ClosedToNewcomers).IsFalse();
        await Assert.That(rig.Sessions.MayOpen).IsTrue().Because("nothing installs any more");
        await Assert.That(rig.IndexOf("install came to nothing")).IsGreaterThan(rig.IndexOf("close sessions"));
        await Assert.That((await updates.ReadAsync()).State).IsEqualTo(UpdateHoldState.Held);

        // Pressed again, it waits for the same close.
        installing = updates.InstallNowAsync("1.2.0", CancellationToken.None);

        await WaitUntilAsync(() => rig.EventsStartingWith("close sessions").Count is 2, "the second press closed nothing");
        await Assert.That(installing.IsCompleted).IsFalse();

        rig.Sessions.CloseWaits.SetResult();

        await Assert.That(await installing.WaitAsync(TestDefaults.InProcessHang)).IsNull();
        await Assert.That(rig.EventsStartingWith("apply").Count).IsEqualTo(1);
    }

    /// <summary>
    /// "Install now" keeps sessions from opening while it closes the open ones. When the package cannot be handed over the
    /// background goes on, and so do its sessions.
    /// </summary>
    [Test]
    public async Task SessionsOpenAgainWhenAnInstallNowCannotBeHandedOver()
    {
        using var rig = new BackgroundUpdateRig();

        rig.Relays.Connect(BusyRelay(rig, "a"));
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");
        rig.Client.ApplyFailure = new InvalidOperationException("Update.exe is missing");

        var updates = await rig.StartAsync();
        var refused = await updates.InstallNowAsync("1.2.0", CancellationToken.None).WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(refused).Contains("Update.exe is missing");
        await Assert.That(rig.IndexOf("close sessions")).IsGreaterThanOrEqualTo(0);
        await Assert.That(rig.Sessions.MayOpen).IsTrue();
        await Assert.That(rig.Relays.ClosedToNewcomers).IsFalse();
    }

    /// <summary>
    /// The installed toast counts what each app needs, and a relay that dials again is listed with both its connections.
    /// The toast is given its conversation once.
    /// </summary>
    [Test]
    public async Task AnInstallHandsTheInstalledToastARelayThatDialledAgainOnce()
    {
        using var rig = new BackgroundUpdateRig();
        rig.Relays.Connect(BusyRelay(rig, "a") with { Reconnect = RelayReconnect.McpReconnect });
        rig.Relays.Connect(BusyRelay(rig, "b") with { Reconnect = RelayReconnect.McpReconnect });
        rig.Relays.OnceEach = [BusyRelay(rig, "a and b") with { Reconnect = RelayReconnect.McpReconnect }];
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");

        var updates = await rig.StartAsync();

        _ = updates.InstallNowAsync("1.2.0", CancellationToken.None);

        await WaitUntilAsync(() => rig.EventsStartingWith("reconnects").Count > 0, "the toasts were handed nothing");
        await Assert.That(Joined(rig.EventsStartingWith("reconnects"))).IsEqualTo("reconnects 1.2.0 [McpReconnect]");
    }

    /// <summary>
    /// Sessions, relays or a package that cannot be read hold nothing that may be installed: the update waits, and
    /// each failure is a log line.
    /// </summary>
    [Test]
    public async Task WhatCannotBeReadKeepsTheUpdateWaitingAndIsALogLine()
    {
        using (var rig = new BackgroundUpdateRig())
        {
            rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");
            rig.Sessions.CountdownsFailure = new IOException("the sessions' list");

            var updates = await rig.StartAsync();

            await Assert.That(Failures(rig, 63)).Contains("the sessions' list");
            await Assert.That(rig.Log.Logged("Reading the sessions and the relays")).IsTrue();
            await AssertNothingEnded(rig);

            // At the next look it can be read, and nothing holds it.
            rig.Sessions.CountdownsFailure = null;
            updates.Changed();
            rig.Settle();

            await Assert.That(rig.IndexOf("apply 1.2.0 with [--after-update 1.2.0]")).IsGreaterThanOrEqualTo(0);
        }

        using (var rig = new BackgroundUpdateRig())
        {
            rig.Client.StagedCandidate = BackgroundUpdateRig.Candidate("1.2.0");
            rig.Client.StagedFailure = new IOException("the packages folder");

            var updates = await rig.StartAsync();

            await Assert.That(rig.Log.Logged("Reading the staged package")).IsTrue();
            await Assert.That((await updates.ReadAsync()).State).IsEqualTo(UpdateHoldState.None);
        }

        using (var rig = new BackgroundUpdateRig())
        {
            rig.Relays.Connect(QuietRelay(rig, "a"));
            rig.Relays.Answer = _ => No(rig);
            rig.Relays.CallOffFailure = new IOException("the call off");
            rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");

            var updates = await rig.StartAsync();

            await Assert.That(Failures(rig, 63)).IsEqualTo("the call off");
            await Assert.That(rig.Log.Logged("Calling the update off")).IsTrue();
            await Assert.That((await updates.ReadAsync()).State).IsEqualTo(UpdateHoldState.Held);
            await AssertNothingEnded(rig);
        }
    }

    [Test]
    public async Task WithNoRelayConnectedTheUpdateInstallsWithoutAsking()
    {
        using var rig = new BackgroundUpdateRig();
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");

        _ = await rig.StartAsync();

        var applied = rig.IndexOf("apply 1.2.0 with [--after-update 1.2.0]");
        var exited = rig.IndexOf("exit");

        await Assert.That(rig.EventsStartingWith("ask")).IsEmpty();
        await Assert.That(applied).IsGreaterThanOrEqualTo(0).Because(string.Join(" | ", rig.Events));
        await Assert.That(exited).IsGreaterThan(applied);
        await Assert.That(rig.EventsStartingWith("toast")).IsEmpty().Because("an update nothing held raised a toast");
        await Assert.That(rig.Logged(55)).IsTrue().Because("event 55 says nothing held it and nobody was there to ask");
    }

    // The person's install-now.

    [Test]
    public async Task InstallNowRefusesAVersionThatIsNotTheOneHeld()
    {
        using (var rig = new BackgroundUpdateRig())
        {
            rig.Relays.Connect(BusyRelay(rig, "a"));
            rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");

            var updates = await rig.StartAsync();
            var refusal = await updates.InstallNowAsync("1.1.9", CancellationToken.None);

            await Assert.That(refusal).IsNotNull();
            await Assert.That(refusal!).Contains("1.2.0");
            await Assert.That(refusal).Contains("1.1.9");
            await AssertNothingEnded(rig);
            await Assert.That(rig.EventsStartingWith("close sessions")).IsEmpty();
            await Assert.That((await updates.ReadAsync()).State).IsEqualTo(UpdateHoldState.Held);
            await Assert.That(rig.Logged(59)).IsTrue();
        }

        using (var rig = new BackgroundUpdateRig())
        {
            var updates = await rig.StartAsync();
            var refusal = await updates.InstallNowAsync("1.2.0", CancellationToken.None);

            await Assert.That(refusal).IsEqualTo("No update is downloaded and waiting, so there is nothing to install.");
            await AssertNothingEnded(rig);
        }
    }

    /// <summary>In that order, with a call in flight and two sessions that still hold the update.</summary>
    [Test]
    public async Task InstallNowEndsEveryRelayNowClosesEverySessionAndHandsOver()
    {
        using var rig = new BackgroundUpdateRig();
        rig.Relays.Connect(QuietRelay(rig, "a") with { CallInFlight = true });
        rig.Sessions.Open(@"C:\work\hidden", null, visible: false, closesAt: rig.Clock.GetUtcNow() + TimeSpan.FromMinutes(5));
        rig.Sessions.Open(@"C:\work\window", null, visible: true, closesAt: null);
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");

        var updates = await rig.StartAsync();
        var result = await updates.InstallNowAsync("1.2.0", CancellationToken.None);

        await Assert.That(result).IsNull();

        // The background hears of the install before any relay is told to end, so a relay that connects from
        // then on is refused.
        var begun = rig.IndexOf("install begins");
        var ended = rig.IndexOf("end relays now 1.2.0");
        var closed = rig.IndexOf("close sessions");
        var installing = rig.IndexOf("toast installing 1.2.0");
        var applied = rig.IndexOf("apply 1.2.0 with [--after-update 1.2.0]");
        var exited = rig.IndexOf("exit");

        await Assert.That(begun).IsGreaterThanOrEqualTo(0).Because(string.Join(" | ", rig.Events));
        await Assert.That(ended).IsGreaterThan(begun).Because(string.Join(" | ", rig.Events));
        await Assert.That(closed).IsGreaterThan(ended);
        await Assert.That(installing).IsGreaterThan(closed);
        await Assert.That(applied).IsGreaterThan(installing);
        await Assert.That(exited).IsGreaterThan(applied);

        await Assert.That(rig.EventsStartingWith("ask")).IsEmpty();
        await Assert.That(rig.EventsStartingWith("call off")).IsEmpty();
        await Assert.That(rig.IndexOf("install came to nothing")).IsEqualTo(-1).Because("the background is on its way out and takes no relay again");
        await Assert.That((await updates.ReadAsync()).State).IsEqualTo(UpdateHoldState.Installing);
    }

    // What the toast and the page read.

    /// <summary>
    /// A session holds the update from the call that opened it until its countdown runs out, also before its
    /// first browser call and after its browser ended.
    /// </summary>
    [Test]
    public async Task ReadListsASessionWithNoBrowserUpApartAndOnlyWhileItHoldsTheUpdate()
    {
        using var rig = new BackgroundUpdateRig();
        var now = rig.Clock.GetUtcNow();

        rig.Sessions.Open(@"C:\work\never", "fills in a form", visible: true, closesAt: null, browserIsOpen: false);
        rig.Sessions.Open(@"C:\work\counting", null, visible: false, closesAt: now + TimeSpan.FromMinutes(7), browserIsOpen: false);
        rig.Sessions.Open(@"C:\work\run-out", null, visible: false, closesAt: now - TimeSpan.FromMinutes(1), browserIsOpen: false);
        rig.Sessions.Open(@"C:\work\closing", null, visible: false, closesAt: now - TimeSpan.FromMinutes(1));

        var updates = rig.Build();

        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");
        await updates.StartAsync();
        rig.Settle();

        var snapshot = await updates.ReadAsync();

        await Assert.That(snapshot.State).IsEqualTo(UpdateHoldState.Held);
        await Assert.That(string.Join(" ", snapshot.SessionsWithNoBrowser.Select(static session => session.Directory))).IsEqualTo(@"C:\work\never C:\work\counting");
        await Assert.That(snapshot.VisibleWindows).IsEmpty();
        await Assert.That(string.Join(" ", snapshot.HiddenSessions.Select(static session => session.Directory))).IsEqualTo(@"C:\work\closing")
            .Because("a browser that is closing is still up, and one that is not there closes nothing");
    }

    [Test]
    public async Task ReadSplitsTheSessionsByVisibilityAndListsEveryRelay()
    {
        using var rig = new BackgroundUpdateRig();
        var now = rig.Clock.GetUtcNow();
        var hiddenClosesAt = now + TimeSpan.FromMinutes(7);
        var claudeIdleAt = now + TimeSpan.FromMinutes(9);

        rig.Sessions.Open(@"C:\work\hidden", "reads the docs", visible: false, closesAt: hiddenClosesAt);
        rig.Sessions.Open(@"C:\work\window", null, visible: true, closesAt: null);
        rig.Relays.Connect(new RelayState("1", KnownClients.Codex, "0.155.0", @"C:\repo", now - TimeSpan.FromMinutes(3), CallInFlight: false));
        rig.Relays.Connect(new RelayState("2", KnownClients.ClaudeCode, "2.1.300", @"C:\project", claudeIdleAt, CallInFlight: true));
        rig.Relays.Connect(new RelayState("3", null, null, null, now - TimeSpan.FromMinutes(1), CallInFlight: false));

        var updates = rig.Build();

        // Before anything is held: nothing, and no lists.
        var before = await updates.ReadAsync();

        await Assert.That(before.State).IsEqualTo(UpdateHoldState.None);
        await Assert.That(before.Relays).IsEmpty();

        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");
        await updates.StartAsync();
        rig.Settle();

        var snapshot = await updates.ReadAsync();

        await Assert.That(snapshot.State).IsEqualTo(UpdateHoldState.Held);
        await Assert.That(snapshot.Version).IsEqualTo("1.2.0");
        await Assert.That(snapshot.ReadAt).IsEqualTo(rig.Clock.GetUtcNow());

        await Assert.That(snapshot.HiddenSessions.Count).IsEqualTo(1);
        await Assert.That(snapshot.HiddenSessions[0]).IsEqualTo(new HoldingSession(@"C:\work\hidden", "reads the docs", hiddenClosesAt));
        await Assert.That(snapshot.VisibleWindows.Count).IsEqualTo(1);
        await Assert.That(snapshot.VisibleWindows[0]).IsEqualTo(new HoldingSession(@"C:\work\window", null, null));

        await Assert.That(snapshot.Relays.Count).IsEqualTo(3).Because("every connected relay is listed, holding or not");

        var codex = snapshot.Relays.Single(relay => relay.ProjectFolder is @"C:\repo");
        var claude = snapshot.Relays.Single(relay => relay.ProjectFolder is @"C:\project");
        var unnamed = snapshot.Relays.Single(relay => relay.ProjectFolder is null);

        // The client's own name and version, beside the words the protocol uses for it.
        await Assert.That(codex).IsEqualTo(new HoldingRelay("codex-mcp-client 0.155.0", @"C:\repo", now - TimeSpan.FromMinutes(3), false, RelayReconnect.NewConversation)
        {
            Id = "1",
            ClientName = "codex-mcp-client",
            ClientVersion = "0.155.0",
        });

        // Listed, and holding nothing: its countdown has run out and no call is in flight, which is how a reader
        // of the snapshot decides whether a relay holds.
        await Assert.That(codex.IdleAt).IsLessThanOrEqualTo(snapshot.ReadAt);
        await Assert.That(codex.CallInFlight).IsFalse();
        await Assert.That(claude).IsEqualTo(new HoldingRelay("claude-code 2.1.300", @"C:\project", claudeIdleAt, true, RelayReconnect.Unknown)
        {
            Id = "2",
            ClientName = "claude-code",
            ClientVersion = "2.1.300",
        });
        await Assert.That(unnamed.Client).IsEqualTo("unnamed client");
        await Assert.That(unnamed.Reconnect).IsEqualTo(RelayReconnect.Unknown);
    }

    /// <summary>
    /// The core decides every few seconds whether an update may install, and a name decides nothing there, so
    /// only a draw reads the clients' records.
    /// </summary>
    [Test]
    public async Task TheSnapshotADrawReadsNamesEachConversationAndThePassesReadNoName()
    {
        using var rig = new BackgroundUpdateRig();
        var now = rig.Clock.GetUtcNow();
        var window = new ClientWindow("1200-134360600000000000", @"C:\project");

        rig.Relays.Connect(new RelayState("1", KnownClients.ClaudeCode, "2.1.296", @"C:\project", now + TimeSpan.FromMinutes(9), CallInFlight: false) { Reconnect = RelayReconnect.None });
        rig.Relays.Names["1"] = ("aaaaaaaa-1111-4111-8111-111111111111", new ConversationName("Apple scales", IsTitle: true), window);

        var updates = rig.Build();

        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");
        await updates.StartAsync();
        rig.Settle();

        // Passes ran and a download is held, and nothing has drawn the snapshot yet: the rig's toasts are only
        // recorded.
        await Assert.That(rig.Relays.NamedReads).IsEqualTo(0).Because("one of the core's own passes read every client's records");

        var snapshot = await updates.ReadAsync();
        var relay = snapshot.Relays.Single();

        await Assert.That(snapshot.State).IsEqualTo(UpdateHoldState.Held);
        await Assert.That(relay.Label).IsEqualTo(new ConversationName("Apple scales", IsTitle: true));
        await Assert.That(relay.Conversation).IsEqualTo("aaaaaaaa-1111-4111-8111-111111111111");
        await Assert.That(relay.Window).IsEqualTo(window);
        await Assert.That(rig.Relays.NamedReads).IsEqualTo(1).Because("a draw read the names more than once, or not at all");

        // Time passes and the core decides again: it reads no name.
        var reads = rig.Relays.NamedReads;

        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        rig.Settle();

        await Assert.That(rig.Relays.NamedReads).IsEqualTo(reads).Because("one of the core's own passes read every client's records");

        // And the toast's countdown reads the same snapshot with no name in it.
        var countdown = updates.ReadCountdown();

        await Assert.That(countdown.State).IsEqualTo(UpdateHoldState.Held);
        await Assert.That(countdown.Relays.Single().Label).IsNull();
        await Assert.That(countdown.Relays.Single().IdleAt).IsEqualTo(relay.IdleAt);
        await Assert.That(rig.Relays.NamedReads).IsEqualTo(reads).Because("the countdown's read read every client's records");
    }

    // Two more paths the hold depends on.

    [Test]
    public async Task APackageAnEarlierRunStagedIsHeldWithoutADownload()
    {
        using var rig = new BackgroundUpdateRig();
        rig.Relays.Connect(BusyRelay(rig, "a"));
        rig.Client.StagedCandidate = BackgroundUpdateRig.Candidate("1.2.0");

        var updates = await rig.StartAsync();

        await Assert.That((await updates.ReadAsync()).Version).IsEqualTo("1.2.0");
        await Assert.That(rig.Client.Downloads).IsEqualTo(0);
        await Assert.That(Joined(rig.EventsStartingWith("toast ready"))).IsEqualTo("toast ready 1.2.0");
        await Assert.That(rig.Logged(51)).IsTrue().Because("event 51 says an earlier run downloaded it");
    }

    /// <summary>
    /// Velopack writes <c>Update.exe</c> only in a download. So a hand-over that throws deletes the package, and
    /// the next check downloads it again; with the package left in place a damaged <c>Update.exe</c> would stay.
    /// </summary>
    [Test]
    public async Task AHandOverThatFailsRaisesTheFailedToastAndTheBackgroundStays()
    {
        using var rig = new BackgroundUpdateRig();
        rig.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");
        rig.Client.ApplyFailure = new InvalidOperationException("Update.exe is missing");

        var updates = await rig.StartAsync();

        await Assert.That(Joined(rig.EventsStartingWith("toast failed"))).IsEqualTo("toast failed 1.2.0");
        await Assert.That(rig.ExitRequests).IsEqualTo(0);
        await Assert.That((await updates.ReadAsync()).State).IsEqualTo(UpdateHoldState.None);
        await Assert.That(rig.Logged(58)).IsTrue();
        await Assert.That(Joined(rig.EventsStartingWith("drop"))).IsEqualTo("drop 1.2.0");

        // The background takes relays again.
        await Assert.That(Joined(rig.EventsStartingWith("install"))).IsEqualTo("install begins|install came to nothing");

        // The next check downloads it again, and the wait after a first try is over by then.
        rig.Client.ApplyFailure = null;
        rig.Clock.Advance(BackgroundUpdates.CheckInterval - OneTick);

        await Assert.That(rig.EventsStartingWith("apply")).IsEmpty();

        rig.Clock.Advance(OneTick);

        await Assert.That(rig.Client.Checks).IsEqualTo(2);
        await Assert.That(rig.Client.Downloads).IsEqualTo(2);
        await Assert.That(rig.EventsStartingWith("apply").Count).IsEqualTo(1);
        await Assert.That(rig.ExitRequests).IsEqualTo(1);
    }

    /// <summary>A relay whose countdown has run out and that has no call in flight.</summary>
    private static RelayState QuietRelay(BackgroundUpdateRig rig, string id) =>
        new(id, KnownClients.ClaudeCode, "2.1.300", @"C:\project", rig.Clock.GetUtcNow() - TimeSpan.FromMinutes(1), CallInFlight: false);

    /// <summary>A relay whose countdown runs for longer than any test moves the clock.</summary>
    private static RelayState BusyRelay(BackgroundUpdateRig rig, string id) =>
        QuietRelay(rig, id) with { IdleAt = rig.Clock.GetUtcNow() + TimeSpan.FromDays(1) };

    /// <summary>A yes, read against the rig's clock at the moment the relay answers.</summary>
    private static RelayReadiness Yes(BackgroundUpdateRig rig) =>
        new(true, rig.Clock.GetUtcNow() - TimeSpan.FromMinutes(1), CallInFlight: false);

    /// <summary>A no from a relay whose client has just sent a message: its countdown runs ten minutes from now.</summary>
    private static RelayReadiness No(BackgroundUpdateRig rig) =>
        new(false, rig.Clock.GetUtcNow() + TimeSpan.FromMinutes(10), CallInFlight: false);

    private static string Joined(List<string> events) => string.Join('|', events);

    /// <summary>What the records of one event say went wrong, in order.</summary>
    private static string Failures(BackgroundUpdateRig rig, int eventId) =>
        string.Join(", ", rig.Log.Records.Where(record => record.EventId.Id == eventId).Select(record => record.Exception?.Message));

    /// <summary>Toasts that Windows refuses, each with a message of its own.</summary>
    private sealed class FailingToasts : IUpdateToasts
    {
        public Task HeldAsync(string version) => throw new InvalidOperationException("the ready toast");

        public Task InstallingAsync(string version) => throw new InvalidOperationException("the installing toast");

        public Task InstalledAsync(string version) => throw new InvalidOperationException("the installed toast");

        public Task FailedAsync(string version) => throw new InvalidOperationException("the failed toast");

        public Task EndingAsync(string version, IReadOnlyList<RelayReconnect> needs) => throw new InvalidOperationException("the installed toast");
    }

    private static async Task AssertNothingEnded(BackgroundUpdateRig rig)
    {
        await Assert.That(rig.EventsStartingWith("end relays")).IsEmpty().Because(string.Join(" | ", rig.Events));
        await Assert.That(rig.EventsStartingWith("apply")).IsEmpty();
        await Assert.That(rig.EventsStartingWith("toast installing")).IsEmpty();
        await Assert.That(rig.ExitRequests).IsEqualTo(0);
    }
}
