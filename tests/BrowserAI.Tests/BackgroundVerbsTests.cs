// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.App.Page;
using BrowserAI.Background;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// What the background answers a person's start and a stop with before its page exists, while it installs an
/// update and while it stops, and what its toasts read before the update core exists.
/// </summary>
internal sealed class BackgroundVerbsTests
{
    /// <summary>
    /// Each refusal has its own words. A stop leaves an update an update, because the record says at the end
    /// which of the two it was.
    /// </summary>
    [Test]
    public async Task ATabIsRefusedInItsOwnWordsUntilThePageExistsAndWhileUpdatingOrStopping()
    {
        using var logs = new CapturingLoggerProvider();

        var stops = 0;
        var verbs = new BackgroundVerbs(logs.CreateLogger("BrowserAI.Background")) { StopRequested = () => stops++ };

        await Assert.That(verbs.State).IsEqualTo(BackgroundState.Serving);

        var (address, refusal) = await verbs.ShowAsync(page: null);

        await Assert.That(address).IsNull();
        await Assert.That(refusal).Contains("still starting");

        verbs.State = BackgroundState.Updating;
        (address, refusal) = await verbs.ShowAsync("sessions");

        await Assert.That(address).IsNull();
        await Assert.That(refusal).Contains("installing an update");

        // A stop during an update ends the wait and leaves the update an update.
        verbs.Stop();

        await Assert.That(stops).IsEqualTo(1);
        await Assert.That(verbs.State).IsEqualTo(BackgroundState.Updating);

        // A stop while serving marks the background stopping, and its tabs are refused.
        var serving = new BackgroundVerbs(logs.CreateLogger("BrowserAI.Background")) { StopRequested = () => stops++ };

        serving.Stop();

        await Assert.That(stops).IsEqualTo(2);
        await Assert.That(serving.State).IsEqualTo(BackgroundState.Stopping);

        (address, refusal) = await serving.ShowAsync(page: null);

        await Assert.That(address).IsNull();
        await Assert.That(refusal).Contains("stopping");
        await Assert.That(logs.Records.Count(record => record.EventId.Id is 20)).IsEqualTo(2);
    }

    /// <summary>
    /// A page that cannot start its listener is a refusal with a reason, the log has the rest, and the next
    /// start asks again. A page that is closed for good says that the background is stopping.
    /// </summary>
    /// <remarks>
    /// An exception here closes the connection without an answer. A person's start asks again for as long as
    /// that goes on, and then ends the background, and every browser with it, as one that hangs.
    /// </remarks>
    [Test]
    public async Task APageThatCannotStartItsListenerIsRefusedWithAReasonAndTriedAgain()
    {
        using var logs = new CapturingLoggerProvider();

        // No listener can take this port, so its start throws.
        var memory = new StandInMemory { Recall = new PageListenerRecall(System.Net.IPEndPoint.MaxPort + 1, 0) };

        await using var rig = await PageRig.CreateAsync(memory: memory);

        var verbs = new BackgroundVerbs(logs.CreateLogger("BrowserAI.Background")) { Page = rig.Page };
        var (address, refusal) = await verbs.ShowAsync(page: null);

        await Assert.That(address).IsNull();
        await Assert.That(refusal).IsEqualTo("BrowserAI's page could not start its listener; the log says why. Start BrowserAI again, and restart the PC when that does not help.");
        await Assert.That(logs.Records.Count(record => record.EventId.Id is 21 && record.Exception is ArgumentOutOfRangeException)).IsEqualTo(1);
        await Assert.That(verbs.State).IsEqualTo(BackgroundState.Serving);

        memory.Recall = new PageListenerRecall(null, 0);
        (address, refusal) = await verbs.ShowAsync(page: null);

        await Assert.That(refusal).IsNull();
        await Assert.That((await PageRig.GetAsync(address!)).Status).IsEqualTo(200);

        await rig.Page.DisposeAsync();
        (address, refusal) = await verbs.ShowAsync(page: null);

        await Assert.That(address).IsNull();
        await Assert.That(refusal).IsEqualTo("BrowserAI's background is stopping, so it opens no page now. Start it again in a minute.");
    }

    /// <summary>
    /// The word that an install came to nothing takes back neither a stop nor a hand-over. The record is marked
    /// <c>Stopped</c> only in the stopping state, and one left unmarked reads as a crash to the next relay.
    /// </summary>
    [Test]
    public async Task AnInstallThatBeginsKeepsTabsAndLinksServedAndTakesBackNoStop()
    {
        var ask = new LinkAsk(LinkVerb.OpenFolder, PageGate.NewToken(), Folder: "data");
        var verbs = new BackgroundVerbs(NullLogger.Instance);

        verbs.Installing(begun: true);

        await Assert.That(verbs.State).IsEqualTo(BackgroundState.Installing);

        // These verbs have no page, so what a serving background says is that it still starts.
        await Assert.That((await verbs.ShowAsync(page: null)).Refusal).Contains("still starting");
        await Assert.That(((LinkAnswer.Refused)await verbs.LinkAsync(ask)).Sentence).Contains("still starting");

        verbs.Installing(begun: false);

        await Assert.That(verbs.State).IsEqualTo(BackgroundState.Serving);

        verbs.Installing(begun: true);
        verbs.Stop();

        await Assert.That(verbs.State).IsEqualTo(BackgroundState.Stopping).Because("a stop while an update installs is a stop");

        verbs.Installing(begun: false);

        await Assert.That(verbs.State).IsEqualTo(BackgroundState.Stopping);

        verbs.State = BackgroundState.Updating;
        verbs.Installing(begun: false);

        await Assert.That(verbs.State).IsEqualTo(BackgroundState.Updating);
    }

    [Test]
    public async Task AFolderLinkIsToldWhatAStartIsToldWhileTheBackgroundStartsUpdatesOrStops()
    {
        using var logs = new CapturingLoggerProvider();

        var ask = new LinkAsk(LinkVerb.OpenFolder, PageGate.NewToken(), Folder: "data");
        var verbs = new BackgroundVerbs(logs.CreateLogger("BrowserAI.Background"));

        var starting = await verbs.LinkAsync(ask);

        await Assert.That(starting).IsTypeOf<LinkAnswer.Refused>();
        await Assert.That(((LinkAnswer.Refused)starting).Sentence).StartsWith("BrowserAI's background is still starting, so it has no page");

        (string State, BackgroundState Value, string Opening)[] states =
        [
            ("an update", BackgroundState.Updating, "BrowserAI is installing an update, so it opens no "),
            ("a stop", BackgroundState.Stopping, "BrowserAI's background is stopping, so it opens no "),
        ];

        foreach (var (state, value, opening) in states)
        {
            verbs.State = value;

            var (address, tab) = await verbs.ShowAsync(page: null);
            var link = await verbs.LinkAsync(ask);

            await Assert.That(address).IsNull();
            await Assert.That(tab).StartsWith(opening).Because(state);
            await Assert.That(link).IsTypeOf<LinkAnswer.Refused>();
            await Assert.That(((LinkAnswer.Refused)link).Sentence).StartsWith(opening).Because(state);
        }
    }

    /// <summary>
    /// The toasts and the update core need each other: the core raises the toasts, and the ready toast reads the
    /// core's holds once a second. So the toasts are built first, over holds that are pointed at the core later.
    /// </summary>
    [Test]
    public async Task TheToastsReadNothingHeldUntilTheUpdateCoreExistsAndThenTheCoresHolds()
    {
        var deferred = new DeferredUpdateHolds();
        var before = await deferred.ReadAsync();

        await Assert.That(before.State).IsEqualTo(UpdateHoldState.None);
        await Assert.That(before.Version).IsNull();
        await Assert.That(before.Relays).IsEmpty();

        var core = new StandInHolds();

        deferred.Target = core;

        await Assert.That(await deferred.ReadAsync()).IsSameReferenceAs(core.Snapshot);

        // The toasts never install, so the deferred holds only read.
    }

    /// <summary>A listener's memory that answers what the test sets.</summary>
    private sealed class StandInMemory : IPageListenerMemory
    {
        public PageListenerRecall Recall { get; set; }

        public Task<PageListenerRecall> ReadAsync() => Task.FromResult(Recall);

        public Task WriteAsync(int port, int tab, string name) => Task.CompletedTask;
    }

    /// <summary>The update core's holds, as the test sets them.</summary>
    private sealed class StandInHolds : IUpdateHoldsReader
    {
        public UpdateHoldSnapshot Snapshot { get; } =
            UpdateHoldSnapshot.Nothing(DateTimeOffset.UnixEpoch) with { State = UpdateHoldState.Held, Version = "9.9.10-verbs-tests" };

        public Task<UpdateHoldSnapshot> ReadAsync() => Task.FromResult(Snapshot);

        public UpdateHoldSnapshot ReadCountdown() => Snapshot;
    }
}
