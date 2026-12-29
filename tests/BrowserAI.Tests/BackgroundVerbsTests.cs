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

    /// <summary>The update core's holds, as the test sets them.</summary>
    private sealed class StandInHolds : IUpdateHoldsReader
    {
        public UpdateHoldSnapshot Snapshot { get; } =
            UpdateHoldSnapshot.Nothing(DateTimeOffset.UnixEpoch) with { State = UpdateHoldState.Held, Version = "9.9.10-verbs-tests" };

        public Task<UpdateHoldSnapshot> ReadAsync() => Task.FromResult(Snapshot);

        public UpdateHoldSnapshot ReadCountdown() => Snapshot;
    }
}
