// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.Background;
using BrowserAI.Clients;
using BrowserAI.Interop;
using BrowserAI.Page;
using BrowserAI.Proxy;
using BrowserAI.Relay;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// The background's pipe, in this process: what a relay's greeting, a person's start and a stop are answered
/// with, what reaches the session host, and what the roster tells the update core of each relay.
/// </summary>
/// <remarks>
/// Every test runs the product's own server over the rig's session doubles (<see cref="BackgroundServerRig"/>),
/// on a pipe named for the test. No published binary, browser or task is started.
/// </remarks>
internal sealed class BackgroundServerTests
{
    /// <summary>A version an update would install.</summary>
    private const string NextVersion = "9.9.10-background-tests";

    /// <summary>
    /// The greeting below names another pid than the relay's own: the roster takes the pid that Windows reads off the
    /// pipe, because the greeting is only the relay's word.
    /// </summary>
    [Test]
    public async Task AGreetingIsAnsweredWithTheBuildAndPidAndTheRelaysTrafficThenReachesTheSessionHost()
    {
        await using var rig = await BackgroundServerRig.StartAsync();

        var idleAt = rig.Clock.GetUtcNow() + RelayConstants.IdleCountdown;
        using var relay = await rig.ConnectAsync();

        await relay.SendAsync(rig.Hello(idleAt: idleAt));
        var hello = await relay.NextAsync();

        await Assert.That(hello.IdText).IsEqualTo(RelayWire.IdPrefix + "hello");
        await Assert.That(hello.Error).IsNull().Because(hello.Text);
        await Assert.That(Json.Text(hello.Result, "build")).IsEqualTo(BackgroundServerRig.Build);
        await Assert.That((int?)hello.Result?["pid"]).IsEqualTo(Environment.ProcessId);

        // The relay replays its client's handshake, and the MCP server over the session host answers it.
        var initialize = await relay.InitializeAsync();

        await Assert.That(initialize.Error).IsNull().Because(initialize.Text);
        await Assert.That(Json.Text(initialize.Result?["serverInfo"], "name")).IsEqualTo("BrowserAI");
        await Assert.That(Json.Text(initialize.Result, "protocolVersion")).IsEqualTo(TestDefaults.CallerProtocolVersion);

        // The roster takes the relay after the greeting's answer is written and before the MCP server behind the
        // link exists, so the handshake's answer says that it has.
        var (_, greeting, heldIdleAt, callInFlight, _) = rig.Roster.Read().Single();

        await Assert.That(greeting.RelayPid).IsEqualTo(Environment.ProcessId).Because("the relay's pid is read off the pipe, and the greeting's own number is not believed");
        await Assert.That(greeting.ClientPid).IsEqualTo(BackgroundPipeClient.ClientPid);
        await Assert.That(greeting.ClientName).IsEqualTo(BackgroundPipeClient.ClientName);
        await Assert.That(greeting.ClientVersion).IsEqualTo(BackgroundPipeClient.ClientVersion);
        await Assert.That(greeting.Folder).IsEqualTo(BackgroundPipeClient.Folder);
        await Assert.That(greeting.Reconnect).IsEqualTo(RelayReconnect.McpReconnect);
        await Assert.That(heldIdleAt).IsEqualTo(idleAt);
        await Assert.That(callInFlight).IsFalse();

        var state = rig.OnlyRelay();

        await Assert.That(state.Id).IsEqualTo(greeting.Id);
        await Assert.That(state.IdleAt).IsEqualTo(idleAt);
        await Assert.That(state.Reconnect).IsEqualTo(RelayReconnect.McpReconnect);

        // A call reaches the host's sessions: the session it opens is the host's.
        var directory = Path.Combine(rig.Sessions.Root, "opened-through-the-pipe");
        var opened = await relay.RequestAsync("tools/call", Init(directory));

        await Assert.That(opened.IsToolError).IsFalse().Because(opened.ToolText);
        await Assert.That(rig.Host.Sessions.Find(directory)).IsNotNull();

        // The relay goes, and the roster lets it go.
        relay.Dispose();

        await WaitUntilAsync(() => rig.Roster.Count is 0, "the roster still holds a relay whose connection closed");
    }

    /// <summary>
    /// The relay hands the sentence to the model, and reads the kind in <c>data.refusal</c> to tell an update from
    /// the rest. An update or a stop goes before a wrong build.
    /// </summary>
    [Test]
    public async Task EachRefusalCarriesItsSentenceAndItsKindAndNoRefusedRelayIsAdmitted()
    {
        await using var rig = await BackgroundServerRig.StartAsync();
        using var elsewhere = await ScratchDirectory.CreateAsync("background-other-data-root");

        const string Older = "9.9.8-an-older-build";

        var build = await RefusedAsync(rig, rig.Hello(build: Older));

        await Assert.That(Kind(build)).IsEqualTo(RelayProtocol.RefusedForTheBuild);
        await Assert.That(Sentence(build)).Contains(BackgroundServerRig.Build);
        await Assert.That(Sentence(build)).Contains(Older);

        // No advice to start BrowserAI from the Start Menu: this background is running, and a person's start only
        // asks it for a page.
        await Assert.That(Sentence(build)).DoesNotContain("Start Menu");

        var root = await RefusedAsync(rig, rig.Hello(dataRoot: elsewhere.Path));

        await Assert.That(Kind(root)).IsEqualTo(RelayProtocol.RefusedForTheDataRoot);
        await Assert.That(Sentence(root)).Contains(rig.Identity.DataRoot);
        await Assert.That(Sentence(root)).Contains(elsewhere.Path);

        // The data root holds the browsers, the session index and the log, and not the sessions.
        await Assert.That(Sentence(root)).StartsWith($"This background serves the data root '{rig.Identity.DataRoot}', and the client's BrowserAI was registered for '{elsewhere.Path}'");

        var none = await RefusedAsync(rig, BackgroundPipeClient.Hello(BackgroundServerRig.Build, dataRoot: null, rig.Clock.GetUtcNow()));

        await Assert.That(Kind(none)).IsEqualTo(RelayProtocol.RefusedForTheDataRoot);
        await Assert.That(Sentence(none)).EndsWith("and the client's BrowserAI was registered for no data root, so it is not served here.");

        // The control: the same root in another spelling is served.
        using (var sameRoot = await rig.ConnectAsync())
        {
            await sameRoot.SendAsync(rig.Hello(dataRoot: rig.Identity.DataRoot.ToUpperInvariant() + Path.DirectorySeparatorChar));

            var served = await sameRoot.NextAsync();

            await Assert.That(served.Result).IsNotNull().Because(served.Text);

            // Its handshake's answer says that the roster took it, so the wait below is for its leaving.
            _ = await sameRoot.InitializeAsync();
        }

        await WaitUntilAsync(() => rig.Roster.Count is 0, "the roster still holds the relay that was served and has gone");

        // An update goes before the build, so a relay of another build is told of the update.
        rig.Verbs.State = BackgroundState.Updating;

        var updating = await RefusedAsync(rig, rig.Hello(build: Older));

        await Assert.That(Kind(updating)).IsEqualTo(RelayProtocol.RefusedForAnUpdate);
        await Assert.That(Sentence(updating)).Contains("installing an update");

        rig.Verbs.State = BackgroundState.Stopping;

        var stopping = await RefusedAsync(rig, rig.Hello(build: Older));

        await Assert.That(Kind(stopping)).IsEqualTo(RelayProtocol.RefusedWhileStopping);
        await Assert.That(Sentence(stopping)).Contains("stopping");

        // Four kinds, four sentences, and every one of them an invalid request.
        string?[] sentences = [Sentence(build), Sentence(root), Sentence(updating), Sentence(stopping)];

        await Assert.That(sentences.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(4);

        foreach (var refusal in new[] { build, root, none, updating, stopping })
        {
            await Assert.That((int?)refusal.Error?["code"]).IsEqualTo(-32600).Because(refusal.Text);
        }
    }

    /// <summary>
    /// The update has ended the relays and not yet handed over to the installer: a relay that connects now would be
    /// told by nobody to end. When the hand-over fails, the background serves again.
    /// </summary>
    /// <remarks>
    /// The update core, the verbs and the roster are the product's own. The package, the hand-over that fails and the
    /// sessions are doubles, and the sessions' close waits for the test, which holds the install at that moment.
    /// </remarks>
    [Test]
    public async Task ARelayThatConnectsWhileAnUpdateInstallsIsRefusedAndServedOnceTheInstallCameToNothing()
    {
        await using var rig = await BackgroundServerRig.StartAsync();
        using var update = new BackgroundUpdateRig();

        const string Version = "1.2.0";
        update.Client.Offer = BackgroundUpdateRig.Candidate(Version);
        update.Client.ApplyFailure = new InvalidOperationException("Update.exe is missing");

        var verbs = new BackgroundVerbs(NullLogger.Instance);
        var sessions = new SessionsTheArmCloses();

        using var updates = new BackgroundUpdates(
            update.Install,
            update.Source,
            _ => update.Client,
            update.Tries,
            rig.Roster,
            sessions,
            update.Folder,
            update.Toasts,
            update.Stamp,
            begun =>
            {
                verbs.Installing(begun);
                rig.Verbs.State = verbs.State;
            },
            () => Task.CompletedTask,
            update.Clock,
            NullLogger.Instance);

        // Both rigs stand for one PC, which has one clock.
        rig.Clock.SetTheWallClock(update.Clock.GetUtcNow() - rig.Clock.GetUtcNow());

        // A relay in the middle of its countdown holds the update, so the person installs it.
        using var held = await rig.ConnectARelayAsync(update.Clock.GetUtcNow() + RelayConstants.IdleCountdown);

        await updates.StartAsync();
        update.Settle();
        await WaitUntilAsync(() => update.EventsStartingWith("toast ready").Count is 1, "the update never came to wait for the relay");

        var installing = updates.InstallNowAsync(Version, CancellationToken.None);

        while ((await held.NextAsync()).Method is not RelayProtocol.End)
        {
        }

        held.Dispose();
        await sessions.Closing.WaitAsync(TestDefaults.InProcessHang);
        await WaitUntilAsync(() => rig.Roster.Count is 0, "the roster still holds the relay the update ended");

        // Between the relays' end and the hand-over.
        var late = await RefusedAsync(rig, rig.Hello());

        await Assert.That(Kind(late)).IsEqualTo(RelayProtocol.RefusedForAnUpdate);

        sessions.Close();

        await Assert.That(await installing.WaitAsync(TestDefaults.InProcessHang)).Contains("could not be handed to the installer");
        await Assert.That(verbs.State).IsEqualTo(BackgroundState.Serving);

        using var after = await rig.ConnectARelayAsync();

        await Assert.That(rig.Roster.Count).IsEqualTo(1);
    }

    /// <summary>
    /// A relay passes on its client's calls from the answer to its greeting on, so from before that answer it counts
    /// for an update that asks nobody, and an update that has begun takes no new one.
    /// </summary>
    [Test]
    public async Task ARelayWhoseGreetingIsBeingAnsweredKeepsAnUpdateFromStartingUnasked()
    {
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var rig = await BackgroundServerRig.StartAsync(greeted: () => held.Task);

        using var relay = await rig.ConnectAsync();
        await relay.SendAsync(rig.Hello());

        try
        {
            await Assert.That((await relay.NextAsync()).Result).IsNotNull();
            await Assert.That(rig.Roster.Connected()).IsEmpty();
            await Assert.That(rig.Roster.TryCloseToNewcomers([])).IsFalse();
        }
        finally
        {
            // Also when this fails: the background ends only once every greeting is answered.
            held.SetResult();
        }

        await WaitUntilAsync(() => rig.Roster.Count is 1, "the relay never came into the roster");

        await Assert.That(rig.Roster.TryCloseToNewcomers([])).IsFalse().Because("the relay that connected agreed to nothing");
        await Assert.That(rig.Roster.TryCloseToNewcomers([rig.OnlyRelay().Id])).IsTrue();

        var late = await RefusedAsync(rig, rig.Hello(), others: 1);

        await Assert.That(Kind(late)).IsEqualTo(RelayProtocol.RefusedForAnUpdate);

        rig.Roster.OpenToNewcomers();

        using var after = await rig.ConnectARelayAsync();

        await Assert.That(rig.Roster.Count).IsEqualTo(2);
    }

    /// <summary>
    /// The notification after an update counts what the relays it ended need, and one whose greeting was being answered
    /// is ended as well. A relay that dials again while its lost connection has not ended counts once.
    /// </summary>
    /// <param name="dialsAgain">Whether an earlier connection of the same relay is still there.</param>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task WhatARelayNeedsIsKeptAlsoWhenItsGreetingIsBeingAnsweredAsAnUpdateInstalls(bool dialsAgain)
    {
        const string Version = "1.2.0";

        var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var greeted = Task.CompletedTask;

        await using var rig = await BackgroundServerRig.StartAsync(greeted: () => Volatile.Read(ref greeted));
        using var core = new BackgroundUpdateRig();

        // Both rigs stand for one PC, which has one clock.
        rig.Clock.Advance(core.Clock.GetUtcNow() - rig.Clock.GetUtcNow());

        using var lost = dialsAgain ? await rig.ConnectARelayAsync(core.Clock.GetUtcNow() + RelayConstants.IdleCountdown) : null;

        Volatile.Write(ref greeted, answered.Task);

        using var relay = await rig.ConnectAsync();
        Task<string?> installing;

        try
        {
            await relay.SendAsync(rig.Hello());
            await Assert.That((await relay.NextAsync()).Result).IsNotNull();
            await Assert.That(rig.Roster.Count).IsEqualTo(dialsAgain ? 1 : 0);

            core.Client.Offer = BackgroundUpdateRig.Candidate(Version);

            var updates = await core.StartAsync(relays: rig.Roster);

            await Assert.That(core.EventsStartingWith("reconnects")).IsEmpty().Because("nothing installs unasked while a relay connects");

            installing = updates.InstallNowAsync(Version, CancellationToken.None);
            await WaitUntilAsync(() => core.EventsStartingWith("reconnects").Count is 1, "nothing was kept for the notification after the update");
            await Assert.That(core.EventsStartingWith("reconnects")[0]).IsEqualTo($"reconnects {Version} [{nameof(RelayReconnect.McpReconnect)}]");
        }
        finally
        {
            // Also when this fails: the background ends only once every greeting is answered.
            answered.SetResult();
            lost?.Dispose();
            relay.Dispose();
        }

        await Assert.That(await installing.WaitAsync(TestDefaults.InProcessHang)).IsNull();
    }

    /// <summary>
    /// An update that a person installs asks no relay. One whose greeting is being answered at that moment is in
    /// nobody's list yet when the others are ended, so it is told as soon as it is, and the install waits until it has
    /// gone as it does for the others. No call of its client is run: the session it opened would end with the background.
    /// </summary>
    [Test]
    public async Task ARelayWhoseGreetingIsBeingAnsweredWhileAnUpdateEndsTheRelaysIsEndedAsWell()
    {
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var rig = await BackgroundServerRig.StartAsync(greeted: () => held.Task);
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);

        var directory = Path.Combine(rig.Sessions.Root, "opened-while-an-update-installs");
        Task ending;

        using (var relay = await rig.ConnectAsync())
        {
            await relay.SendAsync(rig.Hello());

            try
            {
                await Assert.That((await relay.NextAsync()).Result).IsNotNull();

                // What Install now does with the relays, before it closes the sessions.
                await Assert.That(rig.Roster.TryCloseToNewcomers(agreed: null)).IsTrue();
                ending = rig.Roster.EndAllAsync(NextVersion, now: true, hang.Token);
                await Assert.That(ending.IsCompleted).IsFalse().Because("the install goes on although a relay that was greeted has not heard of it");
            }
            finally
            {
                held.SetResult();
            }

            // What a relay sends after the answer: its client's handshake, and the call it held.
            await relay.SendAsync(RelayRig.InitializeFrame(BackgroundPipeClient.ClientName, BackgroundPipeClient.ClientVersion));
            await relay.SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = "held", ["method"] = "tools/call", ["params"] = Init(directory) }.ToJsonString());

            var next = await relay.NextAsync();

            await Assert.That(next.Method).IsEqualTo(RelayProtocol.End).Because(next.Text);
            await Assert.That((bool?)next.Params!["now"]).IsTrue();
            await Assert.That(Json.Text(next.Params, "version")).IsEqualTo(NextVersion);
            await Assert.That(ending.IsCompleted).IsFalse().Because("the install goes on although the relay it told has not gone");
        }

        await ending.WaitAsync(TestDefaults.InProcessHang);
        await WaitUntilAsync(() => rig.Roster.Count is 0, "the roster still holds the relay that was ended");
        await Assert.That(rig.Host.Sessions.HeldCount).IsEqualTo(0);
        await Assert.That(Directory.Exists(directory)).IsFalse().Because("a call was run for a relay that an update had ended");

        // The install came to nothing, so the next relay is served.
        rig.Roster.OpenToNewcomers();

        using var after = await rig.ConnectARelayAsync();

        await Assert.That(rig.Roster.Count).IsEqualTo(1);
    }

    /// <summary>A relay that goes before its greeting is served leaves no place kept for it, and its going is told.</summary>
    [Test]
    public async Task ARelayThatGoesWhileItIsGreetedKeepsNoUpdateWaiting()
    {
        await using var rig = await BackgroundServerRig.StartAsync(greeted: () => throw new IOException("the relay has gone"));

        using var relay = await rig.ConnectAsync();
        var before = rig.Changes;
        await relay.SendAsync(rig.Hello());

        await WaitUntilAsync(() => rig.Changes > before, "the relay's going was never told");

        await Assert.That(rig.Roster.TryCloseToNewcomers([])).IsTrue();
    }

    /// <summary>
    /// A person's start hands over <c>show</c> and opens the address it gets back, and the uninstall hook sends
    /// <c>stop</c>. Each connection is answered once and closed.
    /// </summary>
    [Test]
    public async Task AShowIsAnsweredWithThePagesAddressAndAStopCallsTheBackgroundsStop()
    {
        await using var rig = await BackgroundServerRig.StartAsync();

        var sessions = await AskAsync(rig, BackgroundPipe.Show, new JsonObject { ["page"] = "sessions" });

        await Assert.That(Json.Text(sessions.Result, "address")).IsEqualTo(FakeBackgroundVerbs.DefaultAddress).Because(sessions.Text);
        await Assert.That((int?)sessions.Result?["pid"]).IsEqualTo(Environment.ProcessId);

        var status = await AskAsync(rig, BackgroundPipe.Show, parameters: null);

        await Assert.That(Json.Text(status.Result, "address")).IsEqualTo(FakeBackgroundVerbs.DefaultAddress).Because(status.Text);
        await Assert.That(string.Join(" | ", rig.Verbs.Pages.Select(page => page ?? "(status)"))).IsEqualTo("sessions | (status)");

        // A page that cannot be handed out says why, in the page's own words.
        rig.Verbs.Address = null;

        var refused = await AskAsync(rig, BackgroundPipe.Show, parameters: null);

        await Assert.That((int?)refused.Error?["code"]).IsEqualTo(-32603).Because(refused.Text);
        await Assert.That(Sentence(refused)).IsEqualTo(rig.Verbs.Refusal);
        await Assert.That(Kind(refused)).IsEqualTo("show");

        // A stop is answered, and the background's stop has run by the time the connection closes.
        var stop = await AskAsync(rig, BackgroundPipe.Stop, parameters: null);

        await Assert.That((bool?)stop.Result?["stopping"]).IsTrue().Because(stop.Text);
        await Assert.That((int?)stop.Result?["pid"]).IsEqualTo(Environment.ProcessId);
        await Assert.That(rig.Verbs.Stops).IsEqualTo(1);

        // Anything else first is refused, by name.
        var unknown = await AskAsync(rig, BackgroundPipe.MethodPrefix + "what-is-this", parameters: null);

        await Assert.That((int?)unknown.Error?["code"]).IsEqualTo(-32601).Because(unknown.Text);
        await Assert.That(Kind(unknown)).IsEqualTo("method");

        // A notification has no id to answer: closed, with no answer and nothing done.
        using (var notifier = await rig.ConnectAsync())
        {
            await notifier.SendAsync($$"""{"jsonrpc":"2.0","method":"{{BackgroundPipe.Show}}"}""");

            await Assert.That(await notifier.ClosedAsync()).IsTrue();
        }

        await Assert.That(rig.Verbs.Pages.Count).IsEqualTo(3);
        await Assert.That(rig.Verbs.Stops).IsEqualTo(1);
    }

    /// <summary>
    /// Asked whether it answers at all, the background does so while its page does not come, and opens nothing for it.
    /// </summary>
    [Test]
    public async Task TheBackgroundSaysThatItLivesWhileItsPageDoesNotCome()
    {
        await using var rig = await BackgroundServerRig.StartAsync(verbs: new FakeBackgroundVerbs { HoldsShow = true });

        var page = AskAsync(rig, BackgroundPipe.Show, parameters: null);

        await WaitUntilAsync(() => rig.Verbs.Pages.Count is 1, "the background never heard that a page was asked for");

        var alive = await AskAsync(rig, BackgroundPipe.Alive, parameters: null);

        await Assert.That((int?)alive.Result?["pid"]).IsEqualTo(Environment.ProcessId).Because(alive.Text);
        await Assert.That(page.IsCompleted).IsFalse();
        await Assert.That(string.Join(" | ", rig.Verbs.Events)).IsEqualTo("show status");

        rig.Verbs.Release();

        await Assert.That(Json.Text((await page).Result, "address")).IsEqualTo(FakeBackgroundVerbs.DefaultAddress);
    }

    /// <summary>
    /// The background reads the stop only once its asker has closed the pipe, so that writing the answer fails. A
    /// background that stopped only after that write would run on.
    /// </summary>
    [Test]
    public async Task AStopWhoseAskerHasGoneStopsTheBackgroundAllTheSame()
    {
        var gone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var rig = await BackgroundServerRig.StartAsync(serving: () => gone.Task.WaitAsync(TestDefaults.InProcessHang));

        using (var asker = await rig.ConnectAsync())
        {
            await asker.SendAsync($$"""{"jsonrpc":"2.0","id":"{{BackgroundPipe.IdPrefix}}stop-1","method":"{{BackgroundPipe.Stop}}"}""");
        }

        _ = gone.TrySetResult();

        await WaitUntilAsync(() => rig.Verbs.Stops > 0 || rig.Logs.Records.Any(record => record.EventId.Id is 5), "the background neither stopped nor dropped the connection");

        var said = string.Join(" | ", rig.Logs.Records.Select(record => record.Message));

        await Assert.That(rig.Verbs.Stops).IsEqualTo(1).Because(said);
        await Assert.That(said).Contains("before the answer to its stop was written").And.DoesNotContain("The background goes on serving the others");
    }

    /// <summary>
    /// The listener gives every connection a task of its own. One that never writes, and one that sends half a
    /// message, keep no other waiting; the half one is served once it is finished, and the silent one is refused when
    /// its time runs out.
    /// </summary>
    /// <remarks>
    /// That time runs on the rig's clock, which the test moves last, so that everything else is served while none of
    /// it has passed.
    /// </remarks>
    [Test]
    public async Task AConnectionThatNeverSendsItsFirstMessageHoldsUpNoOther()
    {
        await using var rig = await BackgroundServerRig.StartAsync(boundOnTheClock: true);

        using var silent = await rig.ConnectAsync();

        await rig.FirstMessageBoundsArmedAsync(1);

        using var halfway = await rig.ConnectAsync();

        await rig.FirstMessageBoundsArmedAsync(2);
        await halfway.SendPartAsync("""{"jsonrpc":"2.0","id":"browserai-start-half","method":""");

        // A start behind both is answered.
        var shown = await AskAsync(rig, BackgroundPipe.Show, parameters: null);

        await Assert.That(Json.Text(shown.Result, "address")).IsEqualTo(FakeBackgroundVerbs.DefaultAddress).Because(shown.Text);

        // And so is a relay.
        using (var relay = await rig.ConnectAsync())
        {
            await relay.SendAsync(rig.Hello());

            var greeted = await relay.NextAsync();

            await Assert.That(greeted.Result).IsNotNull().Because(greeted.Text);
        }

        // The half-sent first message, finished now, is served as any other.
        await halfway.SendAsync("\"" + BackgroundPipe.Show + "\"}");

        var late = await halfway.NextAsync();

        await Assert.That(late.IdText).IsEqualTo("browserai-start-half");
        await Assert.That(Json.Text(late.Result, "address")).IsEqualTo(FakeBackgroundVerbs.DefaultAddress).Because(late.Text);

        // The one that never wrote anything is refused when its time runs out, and closed.
        rig.Clock.Advance(BackgroundServer.FirstFrameBound);

        var refused = await silent.NextAsync();

        await Assert.That(Kind(refused)).IsEqualTo("firstMessage").Because(refused.Text);
        await Assert.That(await silent.ClosedAsync()).IsTrue();
        await Assert.That(rig.Verbs.Pages.Count).IsEqualTo(2);
    }

    /// <summary>
    /// The background waits as long for a first message as a relay waits before it calls a background hung, so a busy
    /// PC costs no client its connection. One tick before the end the message is still served.
    /// </summary>
    [Test]
    public async Task AFirstMessageIsWaitedForAsLongAsABackgroundMayBeSilent()
    {
        await using var rig = await BackgroundServerRig.StartAsync(boundOnTheClock: true);

        using var late = await rig.ConnectAsync();

        await rig.FirstMessageBoundsArmedAsync(1);

        // The bound is the relay's for a silent background, to the tick.
        await Assert.That(rig.Clock.UntilTheNewestTimerFires()).IsEqualTo(RelayConstants.HangBound);

        // One tick short of it the connection is still open, and its first message is served.
        rig.Clock.Advance(RelayConstants.HangBound - TimeSpan.FromTicks(ManualClock.OneTick));

        await late.SendAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = BackgroundPipe.IdPrefix + "start-late",
            ["method"] = BackgroundPipe.Show,
        }.ToJsonString());

        var shown = await late.NextAsync();

        await Assert.That(shown.IdText).IsEqualTo(BackgroundPipe.IdPrefix + "start-late");
        await Assert.That(Json.Text(shown.Result, "address")).IsEqualTo(FakeBackgroundVerbs.DefaultAddress).Because(shown.Text);
        await Assert.That(await late.ClosedAsync()).IsTrue();
    }

    /// <summary>
    /// With no answer and no line in the log nobody could say which side had waited. It is told so whether it sent
    /// nothing or half a message.
    /// </summary>
    [Test]
    public async Task AConnectionWhoseFirstMessageHasNotComeWhenTheBoundRunsOutIsRefusedAndClosed()
    {
        await using var rig = await BackgroundServerRig.StartAsync(boundOnTheClock: true);

        using var silent = await rig.ConnectAsync();

        await rig.FirstMessageBoundsArmedAsync(1);

        using var halfway = await rig.ConnectAsync();

        await rig.FirstMessageBoundsArmedAsync(2);
        await halfway.SendPartAsync("""{"jsonrpc":"2.0","id":"browserai-start-half","method":""");

        rig.Clock.Advance(BackgroundServer.FirstFrameBound);

        var seconds = BackgroundServer.FirstFrameBound.TotalSeconds;

        foreach (var connection in new[] { silent, halfway })
        {
            var refused = await connection.NextAsync();

            // The id is there and null, which is how JSON-RPC answers a request whose id it could not read.
            await Assert.That(refused.Json.ContainsKey("id")).IsTrue().Because(refused.Text);
            await Assert.That(refused.Json["id"]).IsNull().Because(refused.Text);
            await Assert.That((int?)refused.Error?["code"]).IsEqualTo(-32600).Because(refused.Text);
            await Assert.That(Kind(refused)).IsEqualTo("firstMessage").Because(refused.Text);
            await Assert.That(Sentence(refused)).IsEqualTo(string.Create(
                CultureInfo.InvariantCulture,
                $"This connection sent no complete first message in the {seconds:0} s after it opened, so the background closes it."));
            await Assert.That(await connection.ClosedAsync()).IsTrue().Because("a refused connection was left open");
        }

        var said = rig.Logs.Records
            .Where(record => record.Category.EndsWith(nameof(BackgroundServer), StringComparison.Ordinal) && record.EventId.Id is 10)
            .Select(record => record.Message)
            .ToList();
        var line = string.Create(
            CultureInfo.InvariantCulture,
            $"A connection from pid {Environment.ProcessId} sent no complete first message in {seconds:0} s, and was refused and closed.");

        await Assert.That(string.Join(" | ", said)).IsEqualTo($"{line} | {line}");
        await Assert.That(rig.Verbs.Pages.Count).IsEqualTo(0);
    }

    /// <summary>
    /// Half of a surrogate pair, or one key twice: .NET gives neither to a reader. The relay passes a client's frame
    /// on as it was written, and an exception in the loop that reads the connection would close it and cut off every
    /// call the client has running.
    /// </summary>
    /// <remarks>
    /// That loop reads the thread that a call names and the call that a cancellation names, so both are here.
    /// </remarks>
    [Test]
    public async Task AFrameThatCannotBeReadEndsNoRelaysConnection()
    {
        string[] unreadable = ["\"\\ud800\":1", "\"x\":\"\\ud83d\"", "\"x\":1,\"x\":2"];

        List<string> notifications =
        [
            "{\"requestId\":\"\\ud83d\"}",
            "[1]",
            "\"\\ud83d\"",
            .. from members in unreadable select "{" + members + ",\"requestId\":1}",
        ];

        List<string> calls =
        [
            "{\"name\":\"\\ud83d\",\"arguments\":{}}",
            "{\"name\":\"browserai_list\",\"arguments\":{},\"_meta\":{\"threadId\":\"\\ud83d\"}}",
            "{\"name\":\"browserai_list\",\"arguments\":{},\"_meta\":{\"threadId\":\"a\",\"threadId\":\"b\"}}",
            "{\"name\":\"browserai_list\",\"arguments\":{},\"_meta\":[1]}",
            "[1]",
            .. from members in unreadable
               from shape in new[]
               {
                   "{\"name\":\"browserai_list\",\"arguments\":{}," + members + "}",
                   "{\"name\":\"browserai_list\",\"arguments\":{},\"_meta\":{" + members + "}}",
                   "{\"name\":\"browserai_list\",\"arguments\":{" + members + "}}",
               }
               select shape,
        ];

        await using var rig = await BackgroundServerRig.StartAsync();
        using var relay = await rig.ConnectARelayAsync();

        foreach (var parameters in notifications)
        {
            await relay.SendAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/cancelled\",\"params\":" + parameters + "}");
            await Assert.That((await relay.RequestAsync("ping", [])).Result).IsNotNull().Because(parameters);
        }

        for (var at = 0; at < calls.Count; at++)
        {
            await relay.SendAsync("{\"jsonrpc\":\"2.0\",\"id\":\"call-" + at.ToString(CultureInfo.InvariantCulture) + "\",\"method\":\"tools/call\",\"params\":" + calls[at] + "}");
            _ = await relay.AnswerToAsync($"call-{at.ToString(CultureInfo.InvariantCulture)}");
        }

        await Assert.That((await relay.RequestAsync("ping", [])).Result).IsNotNull();
        await Assert.That(rig.Roster.Read().Single().CallInFlight).IsFalse();

        // And the connection reads on: an ordinary call is served.
        var listed = await relay.RequestAsync("tools/call", new JsonObject { ["name"] = "browserai_list", ["arguments"] = new JsonObject { ["directory"] = await ScratchRoot.PathAsync() } });

        await Assert.That(listed.IsToolError).IsFalse().Because(listed.Text);
        await Assert.That(listed.Result).IsNotNull().Because(listed.Text);
    }

    /// <summary>
    /// What a start or a relay says about itself is read member by member: one that is missing or of another kind is not
    /// there. A first message that .NET cannot read, with half of a surrogate pair or a name twice, or whose parameters
    /// are no object, costs its own connection, which is closed without an answer.
    /// </summary>
    [Test]
    public async Task AnOddMemberOfAFirstMessageIsNotThereAndOneThatCannotBeReadEndsItsOwnConnection()
    {
        await using var rig = await BackgroundServerRig.StartAsync();

        (string? Parameters, string Reads)[] shows =
        [
            ("""{"page":"sessions"}""", "sessions"),
            (null, "(status)"),
            ("null", "(status)"),
            ("{}", "(status)"),
            ("""{"page":7}""", "(status)"),
            ("""{"page":null}""", "(status)"),
            ("""{"page":["sessions"]}""", "(status)"),
            ("""{"page":"\ud83d"}""", "(closed)"),
            ("""{"page":"sessions","page":"status"}""", "(closed)"),
            ("[]", "(closed)"),
            ("7", "(closed)"),
        ];

        foreach (var (parameters, reads) in shows)
        {
            var before = rig.Verbs.Pages.Count;
            var answer = await answerAsync(BackgroundPipe.Show, parameters);

            await Assert.That(answer is null ? "(closed)" : rig.Verbs.Pages[before] ?? "(status)").IsEqualTo(reads).Because(parameters ?? "no parameters");
            await Assert.That(rig.Verbs.Pages.Count).IsEqualTo(answer is null ? before : before + 1);
        }

        (string Parameters, string Reads)[] links =
        [
            ("""{"verb":"open-folder","token":"t","folder":"logs"}""", "OpenFolder t logs"),
            ("""{"verb":"open-session","token":"t","session":"s","folder":7}""", "OpenSession t s"),
            ("""{"verb":"open-folder","token":7,"folder":"logs"}""", "(refused)"),
            ("""{"verb":"open-folder","token":"t","folder":""}""", "(refused)"),
            ("""{"verb":"open-folder","token":"t","folder":null}""", "(refused)"),
            ("""{"verb":7,"token":"t","folder":"logs"}""", "(refused)"),
            ("{}", "(refused)"),
            ("""{"verb":"open-folder","token":"t","folder":"\ud83d"}""", "(closed)"),
            ("""{"verb":"open-session","token":"t","session":"s","folder":"\ud83d"}""", "OpenSession t s"),
            ("[]", "(closed)"),
        ];

        foreach (var (parameters, reads) in links)
        {
            var before = rig.Verbs.Links.Count;
            var answer = await answerAsync(BackgroundPipe.Link, parameters);
            var asked = rig.Verbs.Links.Count > before ? rig.Verbs.Links[before] : null;

            await Assert.That(answer is null ? "(closed)" : asked is null ? "(refused)" : $"{asked.Verb} {asked.Token} {asked.Folder}{asked.Session}").IsEqualTo(reads).Because(parameters);
        }

        // A greeting's odd members, behind the two it is judged on.
        const string Uuid = "aaaaaaaa-1111-4111-8111-111111111111";

        (string Members, string Reads)[] greetings =
        [
            ("""{"clientPid":7,"client":{"name":"n","version":"v"},"folder":"f","reconnect":"McpReconnect","window":"w"}""", "7 n v f McpReconnect w"),
            ("""{"clientPid":"7","client":{"name":7,"version":null},"folder":7,"reconnect":7,"window":7}""", "Unknown"),
            ("""{"clientPid":7.5,"client":null,"folder":null,"reconnect":null,"window":null}""", "Unknown"),
            ("""{"clientPid":5000000000,"client":{},"idleAt":7}""", "Unknown"),
            ("""{"clientPid":[7],"idleAt":"no time"}""", "Unknown"),
            ("{}", "Unknown"),
            ("""{"client":7}""", "(closed)"),
            ("""{"client":{"name":"\ud83d"}}""", "(closed)"),
            ("""{"client":{"name":"n","name":"n"}}""", "(closed)"),
            ("""{"folder":"\ud83d"}""", "(closed)"),
            ("""{"idleAt":"\ud83d"}""", "(closed)"),
            ("""{"folder":"f","folder":"g"}""", "(closed)"),
            ($$$"""{"conversation":{"claudeConfig":"c","clientStarted":"7","sessionId":"{{{Uuid}}}","commandLineSessionId":"{{{Uuid}}}","codexHome":"h"}}""", $"Unknown c 7 {Uuid} {Uuid} h"),
            ("""{"conversation":{"claudeConfig":"c","clientStarted":7,"sessionId":7,"commandLineSessionId":null,"codexHome":""}}""", "Unknown c"),
            ("""{"conversation":{"claudeConfig":"c","clientStarted":"-7","sessionId":"x"}}""", "Unknown c"),
            ("""{"conversation":{"claudeConfig":7}}""", "Unknown"),
            ("""{"conversation":["c"]}""", "Unknown"),
            ("""{"conversation":{"claudeConfig":"\ud83d"}}""", "(closed)"),
            ("""{"conversation":{"claudeConfig":"c","claudeConfig":"d"}}""", "(closed)"),
        ];

        foreach (var (members, reads) in greetings)
        {
            await Assert.That(await greetedAsAsync(members)).IsEqualTo(reads).Because(members);
        }

        async Task<WireFrame?> answerAsync(string method, string? parameters)
        {
            using var start = await rig.ConnectAsync();

            return await firstAnswerAsync(start, method, parameters);
        }

        static async Task<WireFrame?> firstAnswerAsync(BackgroundPipeClient start, string method, string? parameters)
        {
            await start.SendAsync("{\"jsonrpc\":\"2.0\",\"id\":\"" + BackgroundPipe.IdPrefix + "odd\",\"method\":\"" + method + "\"" + (parameters is null ? string.Empty : ",\"params\":" + parameters) + "}");

            try
            {
                return await start.NextAsync();
            }
            catch (Exception closed) when (closed is InvalidOperationException or IOException)
            {
                return null;
            }
        }

        async Task<string> greetedAsAsync(string members)
        {
            var judged = JsonNode.Parse(rig.Hello())!["params"]!.AsObject();
            var both = new JsonObject { ["build"] = judged["build"]!.DeepClone(), ["dataRoot"] = judged["dataRoot"]!.DeepClone() }.ToJsonString();

            using var relay = await rig.ConnectAsync();

            var answer = await firstAnswerAsync(relay, RelayProtocol.Hello, both[..^1] + (members is "{}" ? "}" : "," + members[1..]));

            if (answer is null)
            {
                return "(closed)";
            }

            await Assert.That(answer.Result).IsNotNull().Because(answer.Text);
            await WaitUntilAsync(() => rig.Roster.Count is 1, "a relay that was greeted never came into the roster");

            var greeting = (await rig.Roster.NamedAsync()).Single().Greeting;
            var facts = greeting.Conversation;

            relay.Dispose();
            await WaitUntilAsync(() => rig.Roster.Count is 0, "a relay that left stayed in the roster");

            return string.Join(' ', new object?[]
            {
                greeting.ClientPid, greeting.ClientName, greeting.ClientVersion, greeting.Folder, greeting.Reconnect, greeting.Window,
                facts?.ClaudeConfig, facts?.ClientStarted, facts?.SessionId, facts?.CommandLineSessionId, facts?.CodexHome,
            }.Where(static value => value is not null));
        }
    }

    /// <summary>
    /// The loop that reads a relay's connection also reads what the relay says of itself, so an odd notice ends no
    /// connection. One without a time that can be read leaves the countdown as it is.
    /// </summary>
    [Test]
    public async Task AnOddNoticeOfARelayEndsNoConnectionAndMovesNoCountdown()
    {
        await using var rig = await BackgroundServerRig.StartAsync();

        var greeted = rig.Clock.GetUtcNow() + RelayConstants.IdleCountdown;
        using var relay = await rig.ConnectARelayAsync(greeted);

        foreach (var at in new[] { "\"30000\"", "1.5", "0", "-1", "null", "[1]", "99999999999999999999", "9223372036854775807", "\"\\ud83d\"", "1,\"at\":2" })
        {
            await relay.SendAsync("{\"jsonrpc\":\"2.0\",\"method\":\"" + RelayProtocol.Arrived + "\",\"params\":{\"requestId\":\"held\",\"at\":" + at + "}}");
            await Assert.That((await relay.PingAsync()).Result).IsNotNull().Because(at);
        }

        foreach (var idleAt in new[] { "7", "null", "\"no time\"", "\"\\ud83d\"", "[1]", "\"" + RelayWire.Instant(greeted.AddHours(1)) + "\",\"idleAt\":7" })
        {
            await relay.SendAsync("{\"jsonrpc\":\"2.0\",\"method\":\"" + RelayProtocol.Activity + "\",\"params\":{\"idleAt\":" + idleAt + "}}");
            await Assert.That((await relay.PingAsync()).Result).IsNotNull().Because(idleAt);
            await Assert.That(rig.OnlyRelay().IdleAt).IsEqualTo(greeted).Because(idleAt);
        }
    }

    /// <summary>
    /// The constructor takes the name, so a second background fails before it has served anybody, and
    /// <c>Program.RunTheBackgroundAsync</c> reads this <c>HResult</c> to exit quietly.
    /// </summary>
    [Test]
    public async Task ASecondBackgroundOnTheSameNameFailsWithAccessDeniedAndTheFirstServesOn()
    {
        await using var rig = await BackgroundServerRig.StartAsync();

        var second = TryToServe(rig, new FakeBackgroundVerbs(), out var refusal);

        if (second is not null)
        {
            await second.DisposeAsync();
        }

        await Assert.That(refusal).IsNotNull().Because("a second background took a name the first still serves");
        await Assert.That(refusal!.HResult).IsEqualTo(NamedPipes.HResultFromWin32(NamedPipes.ErrorAccessDenied));

        var first = await AskAsync(rig, BackgroundPipe.Show, parameters: null);

        await Assert.That(Json.Text(first.Result, "address")).IsEqualTo(FakeBackgroundVerbs.DefaultAddress).Because(first.Text);

        // The control: with the first gone, the name is free again.
        await rig.Server.DisposeAsync();

        var successor = new FakeBackgroundVerbs { Address = "http://127.0.0.1:47111/the-successor" };
        var third = TryToServe(rig, successor, out var thirdRefusal);

        await Assert.That(thirdRefusal).IsNull();

        await using (third!)
        {
            third!.Start();

            var answered = await AskAsync(rig, BackgroundPipe.Show, parameters: null);

            await Assert.That(Json.Text(answered.Result, "address")).IsEqualTo(successor.Address).Because(answered.Text);
        }
    }

    /// <summary>
    /// A relay's countdown holds an update, and a relay that said yes withdraws it when its client is heard again, so
    /// the update core is told of both at once, and of the second by the relay's name.
    /// </summary>
    /// <remarks>
    /// No test here waits on a clock: the link reads a relay's frames in order, so the answer to a <c>ping</c>
    /// says that the notice before it was handled.
    /// </remarks>
    [Test]
    public async Task TheRosterHearsARelaysActivityAndAWithdrawnYesAndNothingElseOfItsOwnGoesFurther()
    {
        await using var rig = await BackgroundServerRig.StartAsync();

        var greeted = rig.Clock.GetUtcNow() + RelayConstants.IdleCountdown;
        using var relay = await rig.ConnectARelayAsync(greeted);
        var id = rig.OnlyRelay().Id;
        var told = rig.Changes;

        // Activity moves the countdown, and the update core is told.
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        var moved = rig.Clock.GetUtcNow() + RelayConstants.IdleCountdown;

        await relay.SendAsync(Notification(RelayProtocol.Activity, moved));
        _ = await relay.PingAsync();

        await Assert.That(rig.OnlyRelay().IdleAt).IsEqualTo(moved);
        await Assert.That(rig.Changes).IsGreaterThan(told);
        await Assert.That(rig.Withdrawn).IsEmpty();

        // A withdrawn yes is told by the relay's name, and moves the countdown too.
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        var withdrawn = rig.Clock.GetUtcNow() + RelayConstants.IdleCountdown;

        await relay.SendAsync(Notification(RelayProtocol.Withdraw, withdrawn));
        _ = await relay.PingAsync();

        await Assert.That(string.Join(" | ", rig.Withdrawn)).IsEqualTo(id);
        await Assert.That(rig.OnlyRelay().IdleAt).IsEqualTo(withdrawn);

        // A notification of BrowserAI's own that the background does not know is dropped, and a request is refused
        // by the link itself.
        await relay.SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = BackgroundPipe.MethodPrefix + "something-new", ["params"] = new JsonObject() }.ToJsonString());

        var refused = await relay.RequestAsync(BackgroundPipe.MethodPrefix + "what-is-this", parameters: null);

        await Assert.That((int?)refused.Error?["code"]).IsEqualTo(-32601).Because(refused.Text);
        await Assert.That(Sentence(refused)).Contains("does not serve");

        // And the MCP server behind the link goes on answering.
        var ping = await relay.PingAsync();

        await Assert.That(ping.Result).IsNotNull().Because(ping.Text);
        await Assert.That(rig.Withdrawn.Count).IsEqualTo(1);
    }

    /// <summary>
    /// A relay tells its countdown as a moment on the PC's clock, which can be set back after it. Its hold on an update
    /// ends after ten minutes all the same.
    /// </summary>
    [Test]
    public async Task AClockSetBackDoesNotMakeARelayHoldAnUpdateLonger()
    {
        await using var rig = await BackgroundServerRig.StartAsync();

        var greeted = rig.Clock.GetUtcNow() + RelayConstants.IdleCountdown;
        using var relay = await rig.ConnectARelayAsync(greeted);

        rig.Clock.SetTheWallClock(TimeSpan.FromHours(-1));
        await Assert.That(rig.OnlyRelay().IdleAt).IsEqualTo(greeted - TimeSpan.FromHours(1));

        rig.Clock.Advance(RelayConstants.IdleCountdown);
        await Assert.That(rig.OnlyRelay().IdleAt).IsLessThanOrEqualTo(rig.Clock.GetUtcNow());
    }

    /// <summary>
    /// The background asks every relay before it installs an update. An answer that is an error counts as a no.
    /// </summary>
    [Test]
    public async Task AReadyToEndQuestionTravelsOnTheRelaysConnectionAndItsAnswerIsReadAsGiven()
    {
        await using var rig = await BackgroundServerRig.StartAsync();

        var greeted = rig.Clock.GetUtcNow() + RelayConstants.IdleCountdown;
        using var relay = await rig.ConnectARelayAsync(greeted);
        var id = rig.OnlyRelay().Id;

        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);

        // A yes.
        var asking = rig.Roster.AskReadyToEndAsync(id, NextVersion, hang.Token);
        var question = await relay.NextAsync();

        await Assert.That(question.Method).IsEqualTo(RelayProtocol.ReadyToEnd);
        await Assert.That(question.IdText).StartsWith(RelayLink.OwnIdPrefix);
        await Assert.That(Json.Text(question.Params, "version")).IsEqualTo(NextVersion);

        var ranOut = greeted - RelayConstants.IdleCountdown;

        await relay.SendAsync(Frames.Result(question.IdText!, new JsonObject { ["ready"] = true, ["idleAt"] = RelayWire.Instant(ranOut) }));

        await Assert.That(await asking).IsEqualTo(new RelayReadiness(Ready: true, ranOut, CallInFlight: false));

        // A no, with a call in flight.
        asking = rig.Roster.AskReadyToEndAsync(id, NextVersion, hang.Token);
        question = await relay.NextAsync();

        await relay.SendAsync(Frames.Result(question.IdText!, new JsonObject { ["ready"] = false, ["idleAt"] = RelayWire.Instant(greeted), ["callInFlight"] = true }));

        await Assert.That(await asking).IsEqualTo(new RelayReadiness(Ready: false, greeted, CallInFlight: true));

        // An error is a no, with the countdown the roster already holds.
        asking = rig.Roster.AskReadyToEndAsync(id, NextVersion, hang.Token);
        question = await relay.NextAsync();

        await relay.SendAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = question.IdText,
            ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "This relay does not serve it." },
        }.ToJsonString());

        await Assert.That(await asking).IsEqualTo(new RelayReadiness(Ready: false, greeted, CallInFlight: false));

        // An answer in which a member is missing or of another kind says no, with the countdown the roster holds.
        foreach (var odd in new[]
        {
            "{}",
            """{"ready":"true","idleAt":7,"callInFlight":"true"}""",
            """{"ready":1,"idleAt":"no time","callInFlight":1}""",
            """{"ready":null,"idleAt":null,"callInFlight":null}""",
            """{"ready":[true],"idleAt":["x"],"callInFlight":{}}""",
        })
        {
            await Assert.That(await answeredWithAsync(odd)).IsEqualTo(new RelayReadiness(Ready: false, greeted, CallInFlight: false).ToString()).Because(odd);
        }

        // One that cannot be read is an ask that failed, which the update core counts as no answer.
        await Assert.That(await answeredWithAsync("""{"ready":true,"idleAt":"\ud83d"}""")).IsEqualTo(nameof(InvalidOperationException));
        await Assert.That(await answeredWithAsync("""{"ready":true,"ready":true}""")).IsEqualTo(nameof(ArgumentException));
        await Assert.That(await answeredWithAsync("[]")).IsEqualTo(nameof(InvalidOperationException));

        // A relay the roster does not hold is a no at once, and nothing is sent.
        var unknown = await rig.Roster.AskReadyToEndAsync("no-such-relay", NextVersion, hang.Token);

        await Assert.That(unknown).IsEqualTo(new RelayReadiness(Ready: false, rig.Clock.GetUtcNow(), CallInFlight: false));

        // The answers went to the roster and not to the MCP server: the next frame is the answer to this ping.
        var ping = await relay.PingAsync();

        await Assert.That(ping.Result).IsNotNull().Because(ping.Text);

        Task<string> answeredWithAsync(string result) => Json.ReadingAsync(async () =>
        {
            var asked = rig.Roster.AskReadyToEndAsync(id, NextVersion, hang.Token);
            var asks = await relay.NextAsync();

            await relay.SendAsync("{\"jsonrpc\":\"2.0\",\"id\":\"" + asks.IdText + "\",\"result\":" + result + "}");

            return (await asked).ToString();
        });
    }

    /// <summary>
    /// After a call-off a relay goes on as before. Told to end, it answers what it holds and closes its connection,
    /// and the background waits for that.
    /// </summary>
    [Test]
    public async Task ACallOffAndAnEndReachTheRelayAndTheEndWaitsForItsConnectionToClose()
    {
        await using var rig = await BackgroundServerRig.StartAsync();

        using var relay = await rig.ConnectARelayAsync();

        rig.Roster.CallOff(NextVersion);

        var calledOff = await relay.NextAsync();

        await Assert.That(calledOff.Method).IsEqualTo(RelayProtocol.CalledOff);
        await Assert.That(calledOff.IdText).IsNull();
        await Assert.That(Json.Text(calledOff.Params, "version")).IsEqualTo(NextVersion);

        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);
        var ending = rig.Roster.EndAllAsync(NextVersion, now: true, hang.Token);

        var end = await relay.NextAsync();

        await Assert.That(end.Method).IsEqualTo(RelayProtocol.End);
        await Assert.That(end.IdText).IsNull();
        await Assert.That((bool?)end.Params?["now"]).IsTrue();
        await Assert.That(Json.Text(end.Params, "version")).IsEqualTo(NextVersion);

        // The relay is still connected and served, and the end is not done.
        var ping = await relay.PingAsync();

        await Assert.That(ping.Result).IsNotNull().Because(ping.Text);
        await Assert.That(ending.IsCompleted).IsFalse().Because("the end was done while the relay was still connected");

        // The relay closes its end, and the end is done.
        relay.Dispose();

        await ending.WaitAsync(TestDefaults.InProcessHang);
        await WaitUntilAsync(() => rig.Roster.Count is 0, "the roster still holds a relay the end let go");
    }

    /// <summary>
    /// An update ends the relays before it closes the sessions, and a session with no browser up is let go when its
    /// relay's connection closes. Its record has to name the update and not a client that went away.
    /// </summary>
    [Test]
    public async Task ARelayTheUpdateEndsLeavesWhatItDroveRecordingTheUpdate()
    {
        await using var rig = await BackgroundServerRig.StartAsync();

        // The control: a relay that goes on its own.
        var gone = Path.Combine(rig.Sessions.Root, "let-go-when-its-relay-went");

        using (var leaving = await rig.ConnectARelayAsync())
        {
            var opened = await leaving.RequestAsync("tools/call", Init(gone));

            await Assert.That(opened.IsToolError).IsFalse().Because(opened.ToolText);
        }

        await WaitUntilAsync(() => rig.Host.Sessions.Find(gone) is null, "the session of a relay that went was never let go");

        await Assert.That((await SessionLock.ReadRecordAsync(SessionPath.For(gone)))!.LastClose!.Value.Cause).IsEqualTo(SessionCloseCause.Released);

        // The relay the update ends.
        var ended = Path.Combine(rig.Sessions.Root, "let-go-when-the-update-ended-its-relay");

        using var relay = await rig.ConnectARelayAsync();

        var init = await relay.RequestAsync("tools/call", Init(ended));

        await Assert.That(init.IsToolError).IsFalse().Because(init.ToolText);

        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);
        var ending = rig.Roster.EndAllAsync(NextVersion, now: true, hang.Token);

        var end = await relay.NextAsync();

        await Assert.That(end.Method).IsEqualTo(RelayProtocol.End);

        // The relay answers what it holds and closes its end, as it was asked to.
        relay.Dispose();

        await ending.WaitAsync(TestDefaults.InProcessHang);
        await WaitUntilAsync(() => rig.Host.Sessions.Find(ended) is null, "the session of the relay the update ended was never let go");

        var close = (await SessionLock.ReadRecordAsync(SessionPath.For(ended)))!.LastClose!;

        await Assert.That(close.Value.Cause).IsEqualTo(SessionCloseCause.Updating);
        await Assert.That(CloseReasons.Of(close)).EndsWith("to install an update.");
    }

    /// <summary>
    /// A link that fails in another way than a broken pipe, here one that is disposed already, may not stop the round
    /// along the relays, and a call-off that could not reach it is in the log.
    /// </summary>
    [Test]
    public async Task ARelayWhoseLinkFailsKeepsNoOtherFromBeingToldToEnd()
    {
        await using var rig = await BackgroundServerRig.StartAsync();

        // First in the roster's order, ahead of the relay the background accepts next.
        var failing = new FailingRelayLink(new ObjectDisposedException("the failing relay's connection"));
        var greeting = new RelayGreeting("4343-1", 4343, null, BackgroundPipeClient.ClientName, BackgroundPipeClient.ClientVersion, BackgroundPipeClient.Folder, RelayReconnect.McpReconnect);

        _ = rig.Roster.Add(greeting, failing, rig.Clock.GetUtcNow());

        using var relay = await rig.ConnectARelayAsync();

        // The call-off: the real relay hears it, and the one that could not is in the log.
        rig.Roster.CallOff(NextVersion);

        var calledOff = await relay.NextAsync();

        await Assert.That(calledOff.Method).IsEqualTo(RelayProtocol.CalledOff);
        await Assert.That(failing.Told).IsEqualTo(1);
        await Assert.That(rig.Logs.Records.Count(record => record.EventId.Id is 31 && record.Message.Contains(greeting.Id, StringComparison.Ordinal)))
            .IsEqualTo(1).Because("a call-off that could not reach a relay was never seen");

        // The end: the real relay is told, although the one before it fails.
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);
        var ending = rig.Roster.EndAllAsync(NextVersion, now: false, hang.Token);

        await Assert.That(ending.IsFaulted).IsFalse().Because(ending.Exception?.ToString() ?? "faulted");

        var end = await relay.NextAsync();

        await Assert.That(end.Method).IsEqualTo(RelayProtocol.End);
        await Assert.That(failing.Told).IsEqualTo(2);
        await Assert.That(rig.Logs.Records.Count(record => record.EventId.Id is 31)).IsEqualTo(2);

        relay.Dispose();

        await ending.WaitAsync(TestDefaults.InProcessHang);
    }

    /// <summary>A relay that has stopped reading its pipe keeps its own notice waiting, and no other relay's.</summary>
    [Test]
    public async Task ARelayThatReadsNothingKeepsNoOtherFromBeingToldToEnd()
    {
        await using var rig = await BackgroundServerRig.StartAsync();

        // First in the roster's order, ahead of the relay the background accepts next.
        var greeting = new RelayGreeting("4343-1", 4343, null, BackgroundPipeClient.ClientName, BackgroundPipeClient.ClientVersion, BackgroundPipeClient.Folder, RelayReconnect.McpReconnect);

        _ = rig.Roster.Add(greeting, new StalledRelayLink(), rig.Clock.GetUtcNow());

        using var relay = await rig.ConnectARelayAsync();
        using var givesUp = new CancellationTokenSource();

        var ending = rig.Roster.EndAllAsync(NextVersion, now: false, givesUp.Token);

        await Assert.That((await relay.NextAsync()).Method).IsEqualTo(RelayProtocol.End);

        // Whoever asks gives up on the first one.
        await givesUp.CancelAsync();
        _ = await Assert.ThrowsAsync<OperationCanceledException>(() => ending.WaitAsync(TestDefaults.InProcessHang));
    }

    /// <summary>
    /// A stop that listed its connections before the listener had ended would miss one the listener had just taken,
    /// and that one would run on after the stop.
    /// </summary>
    /// <remarks>
    /// <see cref="BackgroundServer.Accepted"/> holds the listener between taking the connection and serving it, until
    /// the stop waits for the listener. The stop's own line says how many connections it waits for.
    /// </remarks>
    [Test]
    public async Task AConnectionAcceptedWhileTheBackgroundStopsIsWaitedFor()
    {
        var accepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var counted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // `serving` holds the conversation open until the stop has listed its connections. Let go earlier, it would
        // end at once under the stop's cancelled token, and whether the stop still found it open would be chance.
        await using var rig = await BackgroundServerRig.StartAsync(
            accepted: async () =>
            {
                _ = accepted.TrySetResult();
                await release.Task.WaitAsync(TestDefaults.InProcessHang);
            },
            serving: () => counted.Task.WaitAsync(TestDefaults.InProcessHang));

        using var client = await rig.ConnectAsync();

        await accepted.Task.WaitAsync(TestDefaults.InProcessHang);

        Task stopping;

        try
        {
            // The stop waits for the listener that is held, so it has begun and cannot end.
            stopping = rig.Server.DisposeAsync().AsTask();

            await Assert.That(stopping.IsCompleted).IsFalse().Because("the stop must wait for the listener the seam holds");
        }
        finally
        {
            _ = release.TrySetResult();
        }

        // The stop writes how many connections it waits for once it has its list, and the conversation is let go
        // then.
        await StopLineWrittenAsync(rig);
        _ = counted.TrySetResult();

        await stopping.WaitAsync(TestDefaults.InProcessHang);

        var waited = rig.Logs.Records.Where(record => record.EventId.Id is 9).Select(record => record.Message).ToList();

        await Assert.That(string.Join(" | ", waited))
            .IsEqualTo("The background's pipe is closed; it waits for 1 open connection(s) to end before it stops.");
        await Assert.That(await client.ClosedAsync()).IsTrue();
    }

    /// <summary>
    /// Windows then answers the wait for a client with 232 (<see cref="NamedPipes.ErrorNoData"/>), and a listener that
    /// ended on it would leave a background nobody can reach. A program that only checks whether the pipe exists can
    /// do this, so the test does: the client comes and goes while the pipe has its name and nothing waits on it.
    /// </summary>
    [Test]
    public async Task AClientThatLeftBeforeTheListenerWaitedKeepsNoOtherOut()
    {
        var gone = -1;

        await using var rig = await BackgroundServerRig.StartAsync(beforeItAccepts: name =>
        {
            using var client = NamedPipes.OpenClient(name, out gone, out _);
        });

        await Assert.That(gone).IsEqualTo(0).Because("the client that left must have connected first");

        using var relay = await rig.ConnectARelayAsync();

        await Assert.That(rig.Roster.Count).IsEqualTo(1);
        await Assert.That(rig.Logs.Records.Count(record => record.Message.StartsWith("The background could not take a connection", StringComparison.Ordinal))).IsEqualTo(0)
            .Because("a client that came and went is no failure of the listener");
    }

    /// <summary>
    /// The refusal is made through <see cref="BackgroundServer.NextInstance"/>, because nothing makes a healthy
    /// Windows refuse one. The wait before each new try runs on the rig's clock, and a run of refusals is one line in
    /// the log.
    /// </summary>
    [Test]
    public async Task AnInstanceWindowsRefusesIsAskedForAgainAndTheConnectedClientIsServed()
    {
        const int Refusals = 2;
        var asked = 0;

        await using var rig = await BackgroundServerRig.StartAsync(
            boundOnTheClock: true,
            nextInstance: name => Interlocked.Increment(ref asked) <= Refusals
                ? throw new IOException("The suite's Windows has no memory for another instance.")
                : NamedPipes.CreateStreamInstance(name));

        using var first = await rig.ConnectAsync();

        for (var refused = 1; refused <= Refusals; refused++)
        {
            await rig.FirstMessageBoundsArmedAsync(refused);
            await Assert.That(rig.Clock.UntilTheNewestTimerFires()).IsEqualTo(ProcessBounds.BackgroundAcceptRetry);
            await Assert.That(Volatile.Read(ref asked)).IsEqualTo(refused);

            rig.Clock.Advance(ProcessBounds.BackgroundAcceptRetry);
        }

        await first.SendAsync(rig.Hello());
        var hello = await first.NextAsync();

        await Assert.That(hello.Error).IsNull().Because(hello.Text);

        using var second = await rig.ConnectARelayAsync();

        await WaitUntilAsync(() => rig.Roster.Count is 2, "the roster never held both relays");
        await Assert.That(rig.Logs.Records.Count(record => record.Message.StartsWith("The background could not take a connection", StringComparison.Ordinal))).IsEqualTo(1)
            .Because("a run of refusals is one line");
    }

    /// <summary>
    /// Waits until the stop has written how many connections it waits for.
    /// </summary>
    private static Task StopLineWrittenAsync(BackgroundServerRig rig) =>
        WaitUntilAsync(() => rig.Logs.Records.Any(record => record.EventId.Id is 9), "the stop never wrote how many connections it waits for");

    /// <summary>
    /// The background's list keeps a connection that has ended until the next one is accepted, so the stop counts the
    /// open ones and not its list.
    /// </summary>
    [Test]
    public async Task TheStopsWaitCountsOnlyConnectionsStillOpenAndWithNoneWritesNoLine()
    {
        // No connection at all.
        await using (var quiet = await BackgroundServerRig.StartAsync())
        {
            await quiet.Server.DisposeAsync();

            var waited = quiet.Logs.Records.Where(record => record.EventId.Id is 9).Select(record => record.Message).ToList();

            await Assert.That(string.Join(" | ", waited)).IsEmpty();
        }

        // A relay that came and went before the stop.
        await using var rig = await BackgroundServerRig.StartAsync();

        using (var gone = await rig.ConnectARelayAsync())
        {
            await Assert.That(rig.Server.OpenConnections).IsEqualTo(1);
        }

        await WaitUntilAsync(() => rig.Server.OpenConnections is 0, "the relay's connection never ended after its client closed it");

        await rig.Server.DisposeAsync();

        var counted = rig.Logs.Records.Where(record => record.EventId.Id is 9).Select(record => record.Message).ToList();

        await Assert.That(string.Join(" | ", counted)).IsEmpty();
    }

    /// <summary>
    /// A relay with a call in flight holds an update. A cancelled request gets no answer in MCP, so the cancellation
    /// ends the count by itself.
    /// </summary>
    /// <remarks>
    /// Every read comes after the answer to a <c>ping</c>, which says that the link has counted the frame before
    /// it.
    /// </remarks>
    [Test]
    public async Task ACallIsInFlightUntilItsAnswerGoesOutOrTheClientCancelsIt()
    {
        var navigate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var snapshot = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour { HoldUntil = navigate.Task };
                child.Tools["browser_snapshot"] = new FakeToolBehaviour { HoldUntil = snapshot.Task };
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
            },
            opensDefaultSession: false);

        await using var rig = await BackgroundServerRig.StartAsync(sessions: sessions);

        // The holds are let go before the background and its sessions are disposed.
        try
        {
            using var relay = await rig.ConnectARelayAsync();

            var directory = Path.Combine(sessions.Root, "held-calls");
            var opened = await relay.RequestAsync("tools/call", Init(directory));

            await Assert.That(opened.IsToolError).IsFalse().Because(opened.ToolText);
            await Assert.That(rig.OnlyRelay().CallInFlight).IsFalse().Because("the call that opened the session was answered");

            // A call the session's child holds is in flight while it is held...
            await relay.SendAsync(Call("held-1", directory, "browser_navigate"));
            _ = await relay.PingAsync();

            await Assert.That(rig.OnlyRelay().CallInFlight).IsTrue();
            await Assert.That(rig.Roster.Read().Single().CallInFlight).IsTrue();

            // ...and not once its answer has gone out.
            navigate.SetResult();

            var (answer, _) = await relay.AnswerToAsync("held-1");

            await Assert.That(answer.IsToolError).IsFalse().Because(answer.ToolText);
            await Assert.That(rig.OnlyRelay().CallInFlight).IsFalse().Because("the call was answered and is still counted");

            // A cancelled call stops counting at its cancellation, answered or not.
            await relay.SendAsync(Call("held-2", directory, "browser_snapshot"));
            _ = await relay.PingAsync();

            await Assert.That(rig.OnlyRelay().CallInFlight).IsTrue();

            await relay.SendAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"held-2","reason":"the suite"}}""");
            _ = await relay.PingAsync();

            await Assert.That(rig.OnlyRelay().CallInFlight).IsFalse().Because("the client cancelled the call and it is still counted");
        }
        finally
        {
            // Nothing may stay held after the test, whatever it asserted.
            _ = navigate.TrySetResult();
            _ = snapshot.TrySetResult();
        }
    }

    /// <summary>
    /// A call's outcome is written after its answer has gone out, which a busy disk can hold up. The next client of
    /// the same session must not be told in that time that another one is driving it.
    /// </summary>
    /// <remarks>
    /// A write lock on the session's store stands in for that disk. It is taken while the child holds the call, so
    /// that the call's own row is there, its answer goes out and its outcome waits.
    /// </remarks>
    [Test]
    public async Task AClientThatLeftWithNothingUnansweredNoLongerDrivesItsSessionWhileItsLastOutcomeWaitsForTheStore()
    {
        var navigate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour { HoldUntil = navigate.Task };
                child.Tools["browser_snapshot"] = new FakeToolBehaviour();
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
            },
            opensDefaultSession: false);

        await using var rig = await BackgroundServerRig.StartAsync(sessions: sessions);

        try
        {
            var directory = Path.Combine(sessions.Root, "left-with-an-outcome-to-write");

            using var next = await rig.ConnectARelayAsync();
            using var leaving = await rig.ConnectARelayAsync();

            var opened = await leaving.RequestAsync("tools/call", Init(directory));

            await Assert.That(opened.IsToolError).IsFalse().Because(opened.ToolText);

            var session = rig.Host.Sessions.Find(directory)!;
            var left = session.AttachedTo!;

            await leaving.SendAsync(Call("last", directory, "browser_navigate"));
            await WaitUntilAsync(() => sessions.SessionChildren.Single().ToolCallsReceived.Contains("browser_navigate"), "the last call never reached the session's child");

            using var store = SqliteDatabase.OpenForWriting(SessionPath.For(directory).DataFile);

            store.Execute("BEGIN IMMEDIATE;");
            navigate.SetResult();

            var (last, _) = await leaving.AnswerToAsync("last");

            await Assert.That(last.IsToolError).IsFalse().Because(last.ToolText);

            leaving.Dispose();

            await WaitUntilAsync(() => !left.IsOpen, "a client that left with every call answered still counts as driving its session while its last call's outcome waits for the store");

            // The connection ends when its client goes, whatever still runs, so nobody drives the session while the
            // outcome waits.
            await WaitUntilAsync(() => session.AttachedTo is null, "a client that left goes on driving its session until its last outcome is written");
            await Assert.That((await RecordedSession.LogOfAsync(directory))[^1].Outcome).IsEqualTo(SessionStore.InFlight).Because("the outcome was written, so the arm showed nothing");

            await next.SendAsync(Call("taken-over", directory, "browser_snapshot"));
            store.Execute("COMMIT;");

            var (answer, _) = await next.AnswerToAsync("taken-over");

            await Assert.That(answer.IsToolError).IsFalse().Because(answer.ToolText);
        }
        finally
        {
            _ = navigate.TrySetResult();
        }
    }

    /// <summary>
    /// The MCP server's end waits for every handler, and a page's script has no time limit. A client that goes while
    /// one runs must not keep its session, or an update waiting, for that long. The call here is never answered.
    /// </summary>
    [Test]
    public async Task AClientThatGoesWhileItsCallRunsLeavesItsSessionToTheNextAndToItsCountdown()
    {
        var clock = new ManualClock();
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour { HoldUntil = never.Task };
                child.Tools["browser_snapshot"] = new FakeToolBehaviour();
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
            },
            opensDefaultSession: false,
            clock: clock);

        await using var rig = await BackgroundServerRig.StartAsync(sessions: sessions);

        using var next = await rig.ConnectARelayAsync();
        using var leaving = await rig.ConnectARelayAsync();

        var directory = Path.Combine(sessions.Root, "left-with-a-call-running");
        var opened = await leaving.RequestAsync("tools/call", Init(directory));

        await Assert.That(opened.IsToolError).IsFalse().Because(opened.ToolText);

        await leaving.SendAsync(Call("endless", directory, "browser_navigate"));
        await WaitUntilAsync(() => sessions.SessionChildren.Single().ToolCallsReceived.Contains("browser_navigate"), "the call never reached the session's child");

        var session = rig.Host.Sessions.Find(directory)!;

        await Assert.That(session.Idle!.ClosesAt).IsNull().Because("a call that runs holds the countdown while its client is there");

        leaving.Dispose();

        await WaitUntilAsync(() => rig.Roster.Count is 1, "a client that went is on the roster for as long as its call runs");
        await WaitUntilAsync(() => session.IsDetached, "the session counts as driven by a client that went");
        await Assert.That(session.Idle!.ClosesAt).IsNotNull().Because("nobody is there and the call holds the countdown");

        // An update reads the countdown and no relay but the one that is there.
        await Assert.That(new BackgroundSessions(rig.Host).Countdowns().Single().ClosesAt).IsEqualTo(clock.GetUtcNow() + session.Idle!.Period);
        await Assert.That(rig.OnlyRelay().CallInFlight).IsFalse();

        await next.SendAsync(Call("taken-over", directory, "browser_snapshot"));

        var (served, _) = await next.AnswerToAsync("taken-over");

        await Assert.That(served.IsToolError).IsFalse().Because(served.ToolText);

        // And the next goes as well, so the countdown runs out with the call still running.
        next.Dispose();
        await WaitUntilAsync(() => session.IsDetached && session.Idle!.ClosesAt is not null, "the session counts as driven by a client that went");
        clock.Advance(session.Idle!.Period);
        await WaitUntilAsync(() => rig.Host.Sessions.HeldCount is 0, "the countdown ran out under a call nobody can want any more, and the session is held");

        // The browser's close ended the call, and its row says that it failed.
        var row = (await RecordedSession.LogOfAsync(directory)).Single(entry => entry.Tool is "browser_navigate");

        await Assert.That(row.Outcome).IsEqualTo(SessionStore.Failed);
    }

    /// <summary>
    /// A session with no browser up is let go when its client goes, but not under a call that is starting the
    /// browser. When that call is done and there is no browser after all, it is. A visible window, with
    /// <paramref name="headed"/>, is looked at from time to time as well as counted down.
    /// </summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ASessionWhoseCallIsStartingTheBrowserIsNotLetGoUnderTheCall(bool headed)
    {
        var clock = new ManualClock();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.CallsOpenABrowser = false;
                child.Tools["browser_navigate"] = new FakeToolBehaviour { HoldUntil = started.Task };
            },
            opensDefaultSession: false,
            clock: clock);

        await using var rig = await BackgroundServerRig.StartAsync(sessions: sessions);

        using var next = await rig.ConnectARelayAsync();
        using var leaving = await rig.ConnectARelayAsync();

        var directory = Path.Combine(sessions.Root, "left-while-the-browser-starts");
        var init = Init(directory);

        init["arguments"]!["headed"] = headed;

        var opened = await leaving.RequestAsync("tools/call", init);

        await Assert.That(opened.IsToolError).IsFalse().Because(opened.ToolText);

        await leaving.SendAsync(Call("starting", directory, "browser_navigate"));
        await WaitUntilAsync(() => sessions.SessionChildren.Single().ToolCallsReceived.Contains("browser_navigate"), "the call never reached the session's child");

        var session = rig.Host.Sessions.Find(directory)!;

        await Assert.That(session.BrowserIsOpen).IsFalse();
        leaving.Dispose();

        // Written once everything the client drove has been judged.
        await WaitUntilAsync(() => rig.Logs.Records.Any(static record => record.Message.Contains(" disconnected; ", StringComparison.Ordinal)), "the client's end was never judged");
        await Assert.That(rig.Host.Sessions.HeldCount).IsEqualTo(1).Because("the session was let go under the call that starts its browser");

        clock.Advance(LiveSession.DetachedWindowLook);
        await Assert.That((await next.PingAsync()).Result).IsNotNull();
        await Assert.That(session.IsDetached).IsTrue();
        await Assert.That(rig.Host.Sessions.HeldCount).IsEqualTo(1).Because("the look at its window let the session go under the call");

        started.SetResult();
        await WaitUntilAsync(() => !session.HasACallRunning, "the call was let go and still runs");

        var row = (await RecordedSession.LogOfAsync(directory)).Single(static entry => entry.Tool is "browser_navigate");

        await Assert.That(row.Outcome).IsEqualTo(SessionStore.Successful);

        // No browser after all, so the next look, or the countdown of a hidden one, ends it.
        clock.Advance(headed ? LiveSession.DetachedWindowLook : session.Idle!.Period);
        await WaitUntilAsync(() => rig.Host.Sessions.HeldCount is 0, "a session with no browser, no call and no client is held");

        // BrowserAI ended it, and nobody closed a window that was never there.
        var end = (await SessionLock.ReadRecordAsync(SessionPath.For(directory)))!.LastClose!;

        await Assert.That(end.Value.Cause).IsEqualTo(SessionCloseCause.Released).Because(CloseReasons.Of(end));
        await Assert.That(end.Value.Unconfirmed).IsFalse();
    }

    /// <summary>
    /// The same for a resume that starts the browser itself: it goes on without its client, and the next one finds the
    /// browser that came up. When none came up after all, the session is let go and its record says so.
    /// </summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ASessionWhoseResumeIsStartingTheBrowserIsNotLetGoUnderTheStart(bool itComesUp)
    {
        var clock = new ManualClock();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tabs = new FakeFirefoxTabs([]);

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.CallsOpenABrowser = false;
                child.Tools["browser_navigate"] = new FakeToolBehaviour();
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
                child.Tools[TabRestore.TabsTool] = itComesUp
                    ? tabs.Behaviour(started.Task)
                    : new FakeToolBehaviour { HoldUntil = started.Task, RawResult = FakeFirefoxTabs.Error("the browser did not start") };
            },
            opensDefaultSession: false,
            clock: clock);

        await InstallationMarker.WriteAsync(Path.Combine(sessions.Environment.Paths.BrowsersDirectory, $"firefox-{BrowserAiPaths.FirefoxRevision}"));
        await using var rig = await BackgroundServerRig.StartAsync(sessions: sessions);

        using var next = await rig.ConnectARelayAsync();
        using var leaving = await rig.ConnectARelayAsync();

        var directory = Path.Combine(sessions.Root, "left-while-its-resume-starts-the-browser");
        var init = Init(directory);

        init["arguments"]!["browser"] = ProvisionedBrowsers.Firefox;
        init["arguments"]!["headed"] = true;

        var opened = await leaving.RequestAsync("tools/call", init);

        await Assert.That(opened.IsToolError).IsFalse().Because(opened.ToolText);

        var closed = await leaving.RequestAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Close,
            ["arguments"] = new JsonObject { ["session"] = directory, ["why"] = "the suite closing it, so that a resume starts the browser" },
        });

        await Assert.That(closed.IsToolError).IsFalse().Because(closed.ToolText);

        var arguments = (JsonObject)init["arguments"]!.DeepClone();

        _ = arguments.Remove("purpose");
        _ = arguments.Remove("browser");
        arguments["why"] = "the suite resuming the session and leaving";

        await leaving.SendAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = "left",
            ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = SessionToolSurface.Resume, ["arguments"] = arguments },
        }.ToJsonString());

        await WaitUntilAsync(() => sessions.SessionChildren[^1].ToolCallsReceived.Contains(TabRestore.TabsTool), "the resume never asked its new child for the tabs");

        var child = sessions.SessionChildren[^1];
        var session = rig.Host.Sessions.Find(directory)!;

        await Assert.That(session.BrowserIsOpen).IsFalse();
        leaving.Dispose();

        // Written once everything the client drove has been judged.
        await WaitUntilAsync(() => rig.Logs.Records.Any(static record => record.Message.Contains(" disconnected; ", StringComparison.Ordinal)), "the client's end was never judged");
        await Assert.That(rig.Host.Sessions.Find(directory)).IsSameReferenceAs(session).Because("the session was let go under the start of its browser");

        clock.Advance(LiveSession.DetachedWindowLook);
        await Assert.That((await next.PingAsync()).Result).IsNotNull();
        await Assert.That(rig.Host.Sessions.Find(directory)).IsSameReferenceAs(session).Because("the look at its window let the session go under the start");
        await Assert.That(child.HasStopped).IsFalse();

        if (itComesUp)
        {
            child.BringTheBrowserUp();
        }

        started.SetResult();
        await session.BrowserStartSettled.WaitAsync(TestDefaults.InProcessHang);

        // Nobody is there to read the answer, and the row has it.
        var row = await RecordedSession.SettledRowAsync(directory, SessionToolSurface.Resume);

        await Assert.That(row.Outcome).IsEqualTo(SessionStore.Successful).Because(row.Failure ?? string.Empty);

        if (itComesUp)
        {
            await next.SendAsync(Call("taken-over", directory, "browser_navigate"));

            var (served, _) = await next.AnswerToAsync("taken-over");

            await Assert.That(served.IsToolError).IsFalse().Because(served.ToolText);
            await Assert.That(sessions.SessionChildren[^1]).IsSameReferenceAs(child);
            await Assert.That(child.ToolCallsReceived).Contains("browser_navigate");
            return;
        }

        await WaitUntilAsync(() => !session.HasACallRunning, "the start is over and still counts as running");
        clock.Advance(LiveSession.DetachedWindowLook);
        await WaitUntilAsync(() => rig.Host.Sessions.HeldCount is 0, "a session with no browser, no start and no client is held");

        var end = (await SessionLock.ReadRecordAsync(SessionPath.For(directory)))!.LastClose!;

        await Assert.That(end.Value.Cause).IsEqualTo(SessionCloseCause.Released).Because(CloseReasons.Of(end));
    }

    /// <summary>
    /// The call can reach its session after its client's end was handled. A session that it attached then would count
    /// as driven for ever, because nothing would detach it any more.
    /// </summary>
    [Test]
    public async Task ACallWhoseClientHasGoneClaimsNoSession()
    {
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false);
        await using var rig = await BackgroundServerRig.StartAsync(sessions: sessions);
        using var relay = await rig.ConnectARelayAsync();

        var directory = SessionPath.For(Path.Combine(sessions.Root, "claimed-too-late")).FullPath;
        var opened = await relay.RequestAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Init,
            ["arguments"] = new JsonObject
            {
                ["directory"] = directory,
                ["purpose"] = "a session its client leaves",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            },
        });

        await Assert.That(opened.IsToolError).IsFalse().Because(opened.ToolText);

        var session = rig.Host.Sessions.Find(directory)!;
        var gone = new CallerConnection(clientProcessId: 4242);

        _ = gone.End();

        // While somebody drives it, the call is told so, as always.
        await Assert.That(session.Claim(gone, out var holder)).IsEqualTo(SessionClaim.HeldElsewhere);
        await Assert.That(holder).IsEqualTo(session.AttachedTo);

        // And once nobody does, the call goes ahead and the session stays nobody's.
        _ = session.DetachFrom(session.AttachedTo!);

        await Assert.That(session.Claim(gone, out _)).IsEqualTo(SessionClaim.Attached);
        await Assert.That(session.IsDetached).IsTrue();

        // The control: a client that is there takes it over.
        var next = new CallerConnection(clientProcessId: 4243);

        await Assert.That(session.Claim(next, out _)).IsEqualTo(SessionClaim.TakenOver);
        await Assert.That(session.AttachedTo).IsEqualTo(next);
    }

    /// <summary>
    /// The page draws a session under the relay its client drives it through, and also under the background that holds
    /// it.
    /// </summary>
    [Test]
    public async Task TheSessionsPageDescribesTheBackgroundAndEachRelayFromMemory()
    {
        await using var rig = await BackgroundServerRig.StartAsync();
        using var relay = await rig.ConnectARelayAsync();
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);

        var directory = Path.Combine(rig.Sessions.Root, "on-the-page");
        var opened = await relay.RequestAsync("tools/call", Init(directory));

        await Assert.That(opened.IsToolError).IsFalse().Because(opened.ToolText);

        var page = new BackgroundPageSessions(rig.Host, rig.Roster, rig.Clock);
        var snapshot = await page.ReadAsync(hang.Token);

        await Assert.That(snapshot.Connections.Count).IsEqualTo(1).Because(string.Join(" | ", snapshot.Connections.Select(connection => connection.Id)));

        var relayed = snapshot.Connections.Single();

        await Assert.That(snapshot.BackgroundProcessId).IsEqualTo(Environment.ProcessId);
        await Assert.That(snapshot.Sessions.Count(session => SamePath(session.Directory, directory))).IsEqualTo(1);

        await Assert.That(relayed.ProcessId).IsEqualTo(Environment.ProcessId).Because("a relay is named by the pid Windows read off its pipe");
        await Assert.That(relayed.Id).IsEqualTo($"{Environment.ProcessId}-{ProcessLiveness.CreationTimeOfThisProcess()}").Because("Windows gives a pid to a later process again, and the page would show that one as the relay before it");
        await Assert.That(relayed.ClientName).IsEqualTo(BackgroundPipeClient.ClientName);
        await Assert.That(relayed.Folder).IsEqualTo(BackgroundPipeClient.Folder);
        await Assert.That(PageBoard.Of(snapshot).Conversations.Single().Sessions.Count(session => SamePath(session.Directory, directory))).IsEqualTo(1).Because("the session its client drives is not drawn under the relay");

        // The update core is told that no browser is up in it yet.
        await Assert.That(new BackgroundSessions(rig.Host).Countdowns().Single().BrowserIsOpen).IsFalse();

        // Reading the page ended no relay.
        await Assert.That(rig.Roster.Count).IsEqualTo(1);
    }

    /// <summary>
    /// A relay that lost its connection and dialled again is on the roster twice until the lost one has ended. The page
    /// shows one conversation, by the later connection, and keeps its name for it when the other goes.
    /// </summary>
    /// <remarks>Every relay of the rig is this process, so each of them is another connection of one relay.</remarks>
    [Test]
    public async Task ARelayThatDialledAgainIsOneConversationOnThePage()
    {
        await using var rig = await BackgroundServerRig.StartAsync();
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);
        using var gone = await rig.ConnectARelayAsync();
        using var lost = await rig.ConnectARelayAsync();

        // The latest one takes the place that this one leaves, so it is not the latest only because it stands last.
        gone.Dispose();
        await WaitUntilAsync(() => rig.Roster.Count is 1, "a relay that went stayed on the roster");

        var before = rig.OnlyRelay().Id;

        using var relay = await rig.ConnectARelayAsync();

        var opened = await relay.RequestAsync("tools/call", Init(Path.Combine(rig.Sessions.Root, "dialled-again")));

        await Assert.That(opened.IsToolError).IsFalse().Because(opened.ToolText);

        var now = rig.Roster.Connected().Select(static each => each.Id).Single(id => !string.Equals(id, before, StringComparison.Ordinal));
        var page = new BackgroundPageSessions(rig.Host, rig.Roster, rig.Clock);
        var keys = new List<string>();

        await Assert.That(rig.Roster.Read().Single().Greeting.Id).IsEqualTo(now);

        foreach (var snapshot in new[] { await page.ReadAsync(hang.Token), await page.PeekAsync() })
        {
            var conversation = PageBoard.Of(snapshot).Conversations.Single();

            await Assert.That(conversation.Sessions.Count).IsEqualTo(1);
            keys.Add(conversation.Key);
        }

        lost.Dispose();
        await WaitUntilAsync(() => rig.Roster.Count is 1, "a relay that went stayed on the roster");

        keys.Add(PageBoard.Of(await page.PeekAsync()).Conversations.Single().Key);

        await Assert.That(keys.Distinct().Count()).IsEqualTo(1).Because("the card that a person chose would no longer be chosen");
    }

    /// <summary>
    /// The names of the conversations are read from files, which takes a while, and both connections of a relay can go
    /// meanwhile. The page is then drawn with that relay one last time, as the one conversation that it was.
    /// </summary>
    [Test]
    public async Task ARelayThatGoesWhileItsNameIsReadIsStillOneConversationWithTheSameKey()
    {
        var name = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = new ConcurrentQueue<string>();

        await using var rig = await BackgroundServerRig.StartAsync(reader: new ConversationReader(ClientRecordFile.Files with
        {
            ReadAll = path =>
            {
                reads.Enqueue(path);
                return name.Task;
            },
        }));

        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);
        using var lost = await connectAsync();
        using var again = await connectAsync();

        var page = new BackgroundPageSessions(rig.Host, rig.Roster, rig.Clock);
        var key = PageBoard.Of(await page.PeekAsync()).Conversations.Single().Key;
        var reading = page.ReadAsync(hang.Token);

        await WaitUntilAsync(() => !reads.IsEmpty, "no name was read");
        lost.Dispose();
        again.Dispose();
        await WaitUntilAsync(() => rig.Roster.Count is 0, "a relay that went stayed on the roster");
        name.SetResult(null);

        await Assert.That(string.Join(" | ", PageBoard.Of(await reading).Conversations.Select(static conversation => conversation.Key))).IsEqualTo(key);
        await Assert.That(PageBoard.Of(await page.ReadAsync(hang.Token)).Conversations).IsEmpty();

        async Task<BackgroundPipeClient> connectAsync()
        {
            var relay = await rig.ConnectAsync();

            await relay.SendAsync(Hello(rig, BackgroundPipeClient.ClientName, new ConversationFacts(rig.Sessions.Root, 1, null, null, null), window: null));
            await Assert.That((await relay.NextAsync()).Result).IsNotNull();
            _ = await relay.InitializeAsync();
            return relay;
        }
    }

    /// <summary>
    /// While a relay dials again, its conversation holds an update once: by the later of its two countdowns, under the
    /// name that the page has for it. Whether the update may install is still asked of each connection.
    /// </summary>
    [Test]
    public async Task ARelayThatDialledAgainHoldsAnUpdateAsOneConversation()
    {
        await using var rig = await BackgroundServerRig.StartAsync();
        using var core = new BackgroundUpdateRig();

        rig.Clock.Advance(core.Clock.GetUtcNow() - rig.Clock.GetUtcNow());

        var now = core.Clock.GetUtcNow();
        var later = now + TimeSpan.FromMinutes(9);

        using var lost = await rig.ConnectARelayAsync(later);
        using var again = await rig.ConnectARelayAsync(now + TimeSpan.FromMinutes(3));

        core.Client.Offer = BackgroundUpdateRig.Candidate("1.2.0");

        var updates = await core.StartAsync(relays: rig.Roster);
        var conversation = PageBoard.Of(await new BackgroundPageSessions(rig.Host, rig.Roster, rig.Clock).PeekAsync()).Conversations.Single();

        foreach (var held in new[] { updates.ReadCountdown(), await updates.ReadAsync() })
        {
            await Assert.That(held.State).IsEqualTo(UpdateHoldState.Held);
            await Assert.That(held.HoldingRelaysAt(now).Count()).IsEqualTo(1).Because("the page counts one active conversation beside it");
            await Assert.That("c-" + held.Relays.Single().Id).IsEqualTo(conversation.Key);
            await Assert.That(held.WaitAt(now)).IsEqualTo(new UpdateWaitReading(UpdateWait.Counting, later));
        }

        await Assert.That(rig.Roster.Connected().Select(static relay => relay.IdleAt).Order()).IsEquivalentTo([now + TimeSpan.FromMinutes(3), later]);
    }

    /// <summary>
    /// The sessions stand by their folder in the listing, on the page and in what an update waits for, so that a
    /// reader finds one where it stood, and one that opens moves no other.
    /// </summary>
    [Test]
    public async Task SessionsStandByTheirFolderInTheListingAndOnThePage()
    {
        await using var rig = await BackgroundServerRig.StartAsync();
        using var relay = await rig.ConnectARelayAsync();
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);

        // Eight of them, because any other order agrees with this one by chance once in forty thousand times.
        string[] open = [inTheRig("delta"), inTheRig("Bravo"), inTheRig("golf"), inTheRig("alpha"), inTheRig("Foxtrot"), inTheRig("echo")];
        string[] closed = [inTheRig("hotel"), inTheRig("Charlie")];

        foreach (var directory in open)
        {
            var opened = await relay.RequestAsync("tools/call", Init(directory));

            await Assert.That(opened.IsToolError).IsFalse().Because(opened.ToolText);
        }

        var index = new SessionIndex(rig.Sessions.Environment.Paths, NullLogger.Instance);

        foreach (var directory in closed)
        {
            var path = SessionPath.For(directory);

            SessionFolders.Create(path);
            await (await SessionLock.TryAcquireAsync(
                path,
                new SessionLockRequest { Browser = ProvisionedBrowsers.Chromium, Purpose = "closed before the listing" },
                NullLogger.Instance)).Acquired!.DisposeAsync();
            await index.RecordAsync(path);
        }

        var listed = await relay.RequestAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.List,
            ["arguments"] = new JsonObject { ["directory"] = rig.Sessions.Root },
        });

        var page = await new BackgroundPageSessions(rig.Host, rig.Roster, rig.Clock).ReadAsync(hang.Token);

        // Together, so that one list in another order does not hide the next.
        using (Assert.Multiple())
        {
            await Assert.That(string.Join('\n', listed.ToolText.Split('\n').Where(line => line.StartsWith(rig.Sessions.Root, StringComparison.OrdinalIgnoreCase)))).IsEqualTo(byFolder(open.Concat(closed)));
            await Assert.That(string.Join('\n', page.Sessions.Select(static session => session.Directory))).IsEqualTo(byFolder(open));
            await Assert.That(string.Join('\n', PageBoard.Of(page).Conversations.Single().Sessions.Select(static session => session.Directory))).IsEqualTo(byFolder(open));
            await Assert.That(string.Join('\n', new BackgroundSessions(rig.Host).Countdowns().Select(static session => session.Directory))).IsEqualTo(byFolder(open));
        }

        string inTheRig(string name) => Path.Combine(rig.Sessions.Root, name);

        static string byFolder(IEnumerable<string> directories) => string.Join('\n', directories.Order(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The page looks once a second. A listing runs on the file-system thread, behind whatever is there already, such
    /// as the delete of a large folder, so a look answers with the traces listed last and the next one has the new
    /// trace.
    /// </summary>
    [Test]
    public async Task ThePagesLookAtTheSessionsWaitsForNoListing()
    {
        await using var rig = await BackgroundServerRig.StartAsync();
        using var relay = await rig.ConnectARelayAsync();
        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);

        var directory = Path.Combine(rig.Sessions.Root, "looked-at");
        var opened = await relay.RequestAsync("tools/call", Init(directory));

        await Assert.That(opened.IsToolError).IsFalse().Because(opened.ToolText);

        var traces = Directory.CreateDirectory(Path.Combine(directory, SessionLayout.OutputFolderName, "traces")).FullName;

        await File.WriteAllTextAsync(Path.Combine(traces, "trace-1.trace"), "a trace", hang.Token);

        var page = new BackgroundPageSessions(rig.Host, rig.Roster, rig.Clock);

        static int tracesIn(SessionsSnapshot snapshot) => snapshot.Sessions.Single().Traces.Count;

        await Assert.That(tracesIn(await page.ReadAsync(hang.Token))).IsEqualTo(1);

        // Twenty looks, because one listing could end in time by itself on a thread with nothing else to do.
        for (var look = 0; look < 20; look++)
        {
            var peeked = page.PeekAsync();

            await Assert.That(peeked.IsCompletedSuccessfully).IsTrue();
            await Assert.That(tracesIn(await peeked)).IsEqualTo(1);
        }

        await File.WriteAllTextAsync(Path.Combine(traces, "trace-2.trace"), "a later trace", hang.Token);

        while (tracesIn(await page.PeekAsync()) is not 2)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), hang.Token);
        }
    }

    /// <summary>
    /// The records are read when the relays are drawn and never kept, so a new title is seen at the next draw. The log
    /// says where a name was found and never holds a title, a prompt or a session id.
    /// </summary>
    /// <remarks>
    /// The records are the suite's own, in scratch, at the pid that the greeting names for its client.
    /// </remarks>
    [Test]
    public async Task AClaudeCodeRelaysConversationIsNamedFromItsClientsRecordsWhenTheRosterIsDrawn()
    {
        const string Session = "aaaaaaaa-1111-4111-8111-111111111111";
        const long Started = 134360637732277608;
        const string Window = "1200-134360600000000000";

        using var scratch = await ScratchDirectory.CreateAsync("background-conversation");
        var config = Path.Combine(scratch.Path, "claude-config");
        var project = Path.Combine(config, "projects", ClaudeCodeRecords.Slug(BackgroundPipeClient.Folder));

        _ = Directory.CreateDirectory(Path.Combine(config, "sessions"));
        _ = Directory.CreateDirectory(project);

        await File.WriteAllTextAsync(
            Path.Combine(config, "sessions", BackgroundPipeClient.ClientPid.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".json"),
            new JsonObject { ["pid"] = BackgroundPipeClient.ClientPid, ["sessionId"] = Session, ["cwd"] = BackgroundPipeClient.Folder, ["procStart"] = Started.ToString(System.Globalization.CultureInfo.InvariantCulture) }.ToJsonString());

        var record = Path.Combine(project, Session + ".jsonl");

        await File.WriteAllTextAsync(record, """
            {"type":"user","message":{"role":"user","content":"weigh the apples"}}
            {"type":"ai-title","aiTitle":"Apple scales"}

            """);

        await using var rig = await BackgroundServerRig.StartAsync();
        using var relay = await rig.ConnectAsync();

        await relay.SendAsync(Hello(rig, BackgroundPipeClient.ClientName, new ConversationFacts(config, Started, null, null, null), Window));
        await Assert.That((await relay.NextAsync()).Result).IsNotNull();
        _ = await relay.InitializeAsync();

        // The update core's own read names nothing and reads nothing.
        await Assert.That(rig.OnlyRelay().Label).IsNull();
        await Assert.That(rig.OnlyRelay().Conversation).IsNull();

        // A draw reads the records.
        var drawn = (await rig.Roster.ConnectedWithNamesAsync()).Single();

        await Assert.That(drawn.Conversation).IsEqualTo(Session);
        await Assert.That(drawn.Label).IsEqualTo(new ConversationName("Apple scales", IsTitle: true));
        await Assert.That(drawn.Window).IsEqualTo(new ClientWindow(Window, BackgroundPipeClient.Folder));

        // And again at the next draw: a rename is seen with no message from anybody.
        await File.AppendAllTextAsync(record, """{"type":"custom-title","customTitle":"Apples, renamed"}""" + "\n");

        await Assert.That((await rig.Roster.ConnectedWithNamesAsync()).Single().Label?.Text).IsEqualTo("Apples, renamed");

        // The sessions page reads the same, with the window.
        var page = await new BackgroundPageSessions(rig.Host, rig.Roster, rig.Clock).ReadAsync(CancellationToken.None);
        var entry = page.Connections.Single();

        await Assert.That(entry.Conversation).IsEqualTo(new ConversationName("Apples, renamed", IsTitle: true));
        await Assert.That(entry.Window?.Key).IsEqualTo(Window);

        // The log says where each was found, each time that changed, and never what.
        var found = rig.Logs.Records.Where(log => log.Category.EndsWith(nameof(RelayRoster), StringComparison.Ordinal)).Select(log => log.Message).ToList();

        await Assert.That(string.Join(" | ", found)).IsEqualTo(
            $"Relay {rig.OnlyRelay().Id}'s conversation was found in the file Claude Code keeps for its process, and its name is the title the model gave it. "
            + $"| Relay {rig.OnlyRelay().Id}'s conversation was found in the file Claude Code keeps for its process, and its name is the title the person gave it.");

        foreach (var secret in new[] { Session, "Apple scales", "Apples, renamed", "weigh the apples" })
        {
            await Assert.That(rig.Logs.Records.Any(log => (log.Message + log.Exception).Contains(secret, StringComparison.Ordinal)))
                .IsFalse().Because($"a log record carries '{secret}'");
        }
    }

    /// <summary>
    /// A person reads these lines, so they hold no raw argument and no method's name.
    /// </summary>
    [Test]
    public async Task TheBackgroundsLinesSayHowItWasStartedAndWhatARelayWasNotToldInWords()
    {
        // The Task Scheduler leaves the placeholder as it is at a sign-in.
        await Assert.That(BrowserAI.Registration.SignInTask.Arguments).EndsWith(" $(Arg0)");

        await Assert.That(Program.HowStarted("$(Arg0)")).IsEqualTo("at sign-in");
        await Assert.That(Program.HowStarted(BrowserAI.Page.Start.PersonStart.StartedByPerson)).IsEqualTo("by a person's start");
        await Assert.That(Program.HowStarted(BrowserAI.Page.Start.PersonStart.StartedByTheInstaller)).IsEqualTo("by the installer after an install");
        await Assert.That(Program.HowStarted(BrowserAI.Page.Start.PersonStart.StartedAfterAnUpdate)).IsEqualTo("by Velopack after an update");
        await Assert.That(Program.HowStarted(BrowserAI.Page.Start.PersonStart.StartedAfterAFailedUpdate)).IsEqualTo("by Velopack after an update that failed");
        await Assert.That(Program.HowStarted(null)).IsEqualTo($"with no {Program.StartedByArgument}");
        await Assert.That(Program.HowStarted("a scheduler of its own")).IsEqualTo($"with {Program.StartedByArgument} 'a scheduler of its own'");

        await Assert.That(RelayRoster.Told(RelayProtocol.CalledOff)).IsEqualTo("that the update was called off");
        await Assert.That(RelayRoster.Told(RelayProtocol.End)).IsEqualTo("to end for the update");
    }

    /// <summary>
    /// Codex names its thread only in a call's <c>_meta</c>, so before the first call there is no name but the folder.
    /// The link reads the thread off the call and passes the call on unchanged.
    /// </summary>
    [Test]
    public async Task ACodexRelayIsNamedByTheThreadItsFirstCallNamed()
    {
        const string Thread = "dddddddd-4444-7444-8444-444444444444";
        const string Other = "eeeeeeee-5555-7555-8555-555555555555";

        using var scratch = await ScratchDirectory.CreateAsync("background-codex");
        var home = Path.Combine(scratch.Path, "codex-home");

        _ = Directory.CreateDirectory(home);
        await File.WriteAllTextAsync(Path.Combine(home, "session_index.jsonl"), $$"""
            {"id":"{{Thread}}","thread_name":"Lemon list","updated_at":"2026-10-08T22:49:45Z"}
            {"id":"{{Other}}","thread_name":"Another thread","updated_at":"2026-10-08T22:50:45Z"}

            """);

        await using var rig = await BackgroundServerRig.StartAsync();
        using var relay = await rig.ConnectAsync();

        await relay.SendAsync(Hello(rig, "codex-mcp-client", new ConversationFacts(null, null, null, null, home), window: null));
        await Assert.That((await relay.NextAsync()).Result).IsNotNull();
        _ = await relay.InitializeAsync();
        _ = await relay.PingAsync();

        var before = (await rig.Roster.ConnectedWithNamesAsync()).Single();

        await Assert.That(before.Label).IsEqualTo(new ConversationName("Codex in BackgroundTests", IsTitle: false));
        await Assert.That(before.Conversation).IsNull();

        // A call that names its thread, as every Codex call does. Its answer, a refusal because it names no
        // session, says that the link has read it.
        _ = await relay.RequestAsync("tools/call", CodexCall(Thread));

        var after = (await rig.Roster.ConnectedWithNamesAsync()).Single();

        await Assert.That(after.Conversation).IsEqualTo(Thread);
        await Assert.That(after.Label).IsEqualTo(new ConversationName("Lemon list", IsTitle: true));

        // A later call that names another thread changes nothing: one server, one thread.
        _ = await relay.RequestAsync("tools/call", CodexCall(Other));

        await Assert.That((await rig.Roster.ConnectedWithNamesAsync()).Single().Label?.Text).IsEqualTo("Lemon list");
    }

    /// <summary>A first message is a prompt, so the log may not hold it.</summary>
    [Test]
    public async Task ACodexRelayWhoseThreadHasNoNameIsCalledByItsFirstMessageAndTheLogSaysOnlyWhere()
    {
        const string Thread = "dddddddd-4444-7444-8444-444444444444";
        const string FirstMessage = "Count the lemons in the crate";

        using var scratch = await ScratchDirectory.CreateAsync("background-codex-first");
        var home = Path.Combine(scratch.Path, "codex-home");
        var day = Path.Combine(home, "sessions", "2026", "10", "09");

        _ = Directory.CreateDirectory(day);
        await File.WriteAllTextAsync(Path.Combine(day, $"rollout-2026-10-09T00-50-42-{Thread}.jsonl"), """
            {"type":"session_meta","payload":{"id":"THREAD","cli_version":"0.162.0"}}
            {"type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"MESSAGE"}]}}
            {"type":"event_msg","payload":{"type":"item_completed","thread_id":"THREAD","item":{"type":"UserMessage","content":[{"type":"text","text":"MESSAGE","text_elements":[]}]}}}

            """.Replace("THREAD", Thread, StringComparison.Ordinal).Replace("MESSAGE", FirstMessage, StringComparison.Ordinal));

        await using var rig = await BackgroundServerRig.StartAsync();
        using var relay = await rig.ConnectAsync();

        await relay.SendAsync(Hello(rig, "codex-mcp-client", new ConversationFacts(null, null, null, null, home), window: null));
        await Assert.That((await relay.NextAsync()).Result).IsNotNull();
        _ = await relay.InitializeAsync();
        _ = await relay.PingAsync();
        _ = await relay.RequestAsync("tools/call", CodexCall(Thread));

        var drawn = (await rig.Roster.ConnectedWithNamesAsync()).Single();

        await Assert.That(drawn.Label).IsEqualTo(new ConversationName(FirstMessage, IsTitle: true));

        var found = rig.Logs.Records.Where(log => log.Category.EndsWith(nameof(RelayRoster), StringComparison.Ordinal)).Select(log => log.Message).ToList();

        await Assert.That(found).Contains($"Relay {rig.OnlyRelay().Id}'s conversation was found in the thread id of Codex's first call that carried one, and its name is the thread's first message, from its rollout.");

        foreach (var secret in new[] { Thread, FirstMessage })
        {
            await Assert.That(rig.Logs.Records.Any(log => (log.Message + log.Exception).Contains(secret, StringComparison.Ordinal)))
                .IsFalse().Because($"a log record carries '{secret}'");
        }
    }

    /// <summary>A relay's greeting for another client, with the facts about its conversation and its window.</summary>
    private static string Hello(BackgroundServerRig rig, string clientName, ConversationFacts facts, string? window)
    {
        var hello = JsonNode.Parse(rig.Hello())!.AsObject();
        var parameters = hello["params"]!.AsObject();

        parameters["client"]!["name"] = clientName;
        parameters[ConversationFacts.Member] = facts.ToJson();

        if (window is not null)
        {
            parameters[ConversationFacts.WindowMember] = window;
        }

        return hello.ToJsonString();
    }

    /// <summary>A call's parameters as Codex sends them: a tool, and its thread in <c>_meta</c>.</summary>
    private static JsonObject CodexCall(string thread) => new()
    {
        ["_meta"] = new JsonObject { ["threadId"] = thread, ["sessionId"] = thread, ["callId"] = "call_suite_1", ["progressToken"] = 1 },
        ["name"] = "browser_navigate",
        ["arguments"] = new JsonObject { ["url"] = "data:text/html,<h1>ok</h1>" },
    };

    /// <summary>Opens a connection, sends one request first, and reads its one answer.</summary>
    private static async Task<WireFrame> AskAsync(BackgroundServerRig rig, string method, JsonObject? parameters)
    {
        using var start = await rig.ConnectAsync();

        await start.SendAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = BackgroundPipe.IdPrefix + "start-1",
            ["method"] = method,
            ["params"] = parameters,
        }.ToJsonString());

        var answer = await start.NextAsync();

        // Answered once and closed, and closed only after whatever the request did.
        await Assert.That(await start.ClosedAsync()).IsTrue().Because($"the background kept a '{method}' connection open after answering it");

        return answer;
    }

    /// <summary>Sends a greeting the background must refuse, and reads the refusal.</summary>
    private static async Task<WireFrame> RefusedAsync(BackgroundServerRig rig, string hello, int others = 0)
    {
        using var relay = await rig.ConnectAsync();

        await relay.SendAsync(hello);

        var answer = await relay.NextAsync();

        await Assert.That(answer.Error).IsNotNull().Because(answer.Text);
        await Assert.That(answer.IdText).IsEqualTo(RelayWire.IdPrefix + "hello");
        await Assert.That(await relay.ClosedAsync()).IsTrue().Because("a refused relay's connection was left open");
        await Assert.That(rig.Roster.Count).IsEqualTo(others).Because("a refused relay was admitted to the roster");

        return answer;
    }

    /// <summary>The sessions of an update core, whose close ends when the test says so.</summary>
    private sealed class SessionsTheArmCloses : IUpdateSessions
    {
        private readonly TaskCompletionSource _closing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Completes once the update has asked for the close.</summary>
        public Task Closing => _closing.Task;

        /// <inheritdoc />
        public IReadOnlyList<SessionCountdown> Countdowns() => [];

        /// <inheritdoc />
        public int RunningCalls => 0;

        /// <inheritdoc />
        public Task CloseAllAsync(CancellationToken cancellationToken)
        {
            _ = _closing.TrySetResult();
            return _closed.Task.WaitAsync(cancellationToken);
        }

        /// <inheritdoc />
        public void OpenAgain()
        {
        }

        /// <summary>Lets the close end.</summary>
        public void Close() => _ = _closed.TrySetResult();
    }

    /// <summary>
    /// A server on the rig's own name and host, not yet accepting, or the reason it could not take the name.
    /// </summary>
    private static BackgroundServer? TryToServe(BackgroundServerRig rig, FakeBackgroundVerbs verbs, out IOException? refusal)
    {
        try
        {
            refusal = null;
            return new BackgroundServer(rig.Host, rig.Identity, new RelayRoster(rig.Clock), verbs, NullLoggerFactory.Instance);
        }
        catch (IOException taken)
        {
            refusal = taken;
            return null;
        }
    }

    /// <summary>A relay's connection that fails every notice it is asked to send, and that has gone already.</summary>
    private sealed class FailingRelayLink(Exception failure) : IRelayLink
    {
        private int _told;

        /// <summary>How many notices it was asked to send.</summary>
        public int Told => Volatile.Read(ref _told);

        /// <inheritdoc />
        public bool CallInFlight => false;

        /// <inheritdoc />
        public Task Closed => Task.CompletedTask;

        /// <inheritdoc />
        public Task<ModelContextProtocol.Protocol.JsonRpcMessage> AskAsync(string method, JsonNode? parameters, CancellationToken cancellationToken) =>
            Task.FromException<ModelContextProtocol.Protocol.JsonRpcMessage>(failure);

        /// <inheritdoc />
        public Task TellAsync(string method, JsonNode? parameters, CancellationToken cancellationToken)
        {
            _ = Interlocked.Increment(ref _told);
            return Task.FromException(failure);
        }
    }

    /// <summary>A relay's connection whose pipe is full, so that a notice is never written.</summary>
    private sealed class StalledRelayLink : IRelayLink
    {
        /// <inheritdoc />
        public bool CallInFlight => false;

        /// <inheritdoc />
        public Task Closed { get; } = new TaskCompletionSource().Task;

        /// <inheritdoc />
        public Task<ModelContextProtocol.Protocol.JsonRpcMessage> AskAsync(string method, JsonNode? parameters, CancellationToken cancellationToken) =>
            new TaskCompletionSource<ModelContextProtocol.Protocol.JsonRpcMessage>().Task.WaitAsync(cancellationToken);

        /// <inheritdoc />
        public Task TellAsync(string method, JsonNode? parameters, CancellationToken cancellationToken) => Closed.WaitAsync(cancellationToken);
    }

    /// <summary>The kind a refusal names in <c>data.refusal</c>.</summary>
    private static string? Kind(WireFrame answer) => Json.Text(answer.Error?["data"], "refusal");

    /// <summary>The sentence a refusal carries.</summary>
    private static string? Sentence(WireFrame answer) => Json.Text(answer.Error, "message");

    /// <summary>A relay's notification of its own, carrying a countdown.</summary>
    private static string Notification(string method, DateTimeOffset idleAt) => new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["method"] = method,
        ["params"] = new JsonObject { ["idleAt"] = RelayWire.Instant(idleAt) },
    }.ToJsonString();

    /// <summary>Whether two spellings name one directory, case aside.</summary>
    private static bool SamePath(string first, string second) =>
        string.Equals(Path.GetFullPath(first).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(second).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The parameters of a <c>browserai_init</c> call. All four settings are in it, because an init that leaves one
    /// out is refused.
    /// </summary>
    private static JsonObject Init(string directory) => new()
    {
        ["name"] = SessionToolSurface.Init,
        ["arguments"] = new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session the background's pipe arms open",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = SessionTimes.HiddenIdleMinutes,
        },
    };

    /// <summary>
    /// A client's call on a session. Only <c>browser_navigate</c> gets a <c>url</c>: another tool would be refused for
    /// an argument that its schema does not have, before the call reaches the child.
    /// </summary>
    private static string Call(string id, string directory, string tool)
    {
        var arguments = new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite holding a call in flight",
        };

        if (tool is "browser_navigate")
        {
            arguments["url"] = "data:text/html,<h1>ok</h1>";
        }

        return new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = "tools/call",
            ["params"] = new JsonObject
            {
                ["name"] = tool,
                ["arguments"] = arguments,
            },
        }.ToJsonString();
    }
}
