// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Json.Nodes;
using BrowserAI.App.Page;
using BrowserAI.Background;
using BrowserAI.Clients;
using BrowserAI.Coordination;
using BrowserAI.Interop;
using BrowserAI.Proxy;
using BrowserAI.Relay;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// The background's pipe, in this process: what a relay's greeting is answered with,
/// what reaches the session host behind it, what a person's start and a stop are
/// answered with, and what the roster the update core reads sees of each relay.
/// </summary>
/// <remarks>
/// <para>
/// <b>S a, the maintainer's words of 2026-10-08, verbatim: <i>"s a"</i></b>: one
/// resident background holds every session, the tab and the update, and every relay,
/// every person's start and the uninstall hook reach it over one pipe whose first
/// message says what the connection is. The design's "Settings travel as arguments and
/// over the pipe" names what a greeting carries and the three refusals a background
/// answers one with, and H1 and RESOLUTIONS 13 name what the roster tells the update
/// core.
/// </para>
/// <para>
/// <b>Every arm runs the product's own server</b> over a session host on the rig's
/// session doubles (<see cref="BackgroundServerRig"/>), on a pipe named for the arm,
/// and talks to it with the suite's own framing. Nothing is started: no published
/// binary, no browser and no task.
/// </para>
/// </remarks>
internal sealed class BackgroundServerTests
{
    /// <summary>A version an update would install, for the agreement's messages.</summary>
    private const string NextVersion = "9.9.10-background-tests";

    /// <summary>
    /// A relay's greeting is answered with the background's build and pid, the roster
    /// holds the relay as its greeting introduced it, and the relay's traffic then
    /// reaches the session host: the handshake, the list and a call that opens a session.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The relay's pid is the one Windows reads off the pipe</b>, never the number its
    /// greeting carries, because the greeting is the relay's word and the pipe is the
    /// kernel's: the greeting below says 4242 and the roster must not believe it.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-09</b> against a background that answered the greeting
    /// with another pid than its own.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // The relay replays its client's handshake, and the MCP server over the
        // session host answers it, and the list.
        var initialize = await relay.InitializeAsync();

        await Assert.That(initialize.Error).IsNull().Because(initialize.Text);
        await Assert.That(Json.Text(initialize.Result?["serverInfo"], "name")).IsEqualTo("BrowserAI");
        await Assert.That(Json.Text(initialize.Result, "protocolVersion")).IsEqualTo(TestDefaults.CallerProtocolVersion);

        // The roster holds it as its greeting introduced it. It takes the relay after
        // the greeting's answer is written and before the MCP server behind the link
        // exists, so the handshake's answer is what says it has.
        var (greeting, heldIdleAt, callInFlight) = rig.Roster.Read().Single();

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

        var list = await relay.ListAsync();
        var names = (list.Result?["tools"] as JsonArray ?? []).Select(tool => Json.Text(tool, "name")).ToList();

        await Assert.That(names).Contains(SessionToolSurface.Init).Because(list.Text);
        await Assert.That(names).Contains("browser_navigate");

        // A call reaches the host's sessions: the session it opens is the host's.
        var directory = Path.Combine(rig.Sessions.Root, "opened-through-the-pipe");
        var opened = await relay.RequestAsync("tools/call", Init(directory));

        await Assert.That(opened.IsToolError).IsFalse().Because(opened.ToolText);
        await Assert.That(rig.Host.Sessions.Find(directory)).IsNotNull();

        // The relay goes, and the roster lets it go.
        relay.Dispose();

        await BackgroundServerRig.WaitUntilAsync(() => rig.Roster.Count is 0, "the roster still holds a relay whose connection closed");
    }

    /// <summary>
    /// Each refusal of a greeting carries its own sentence and its kind in
    /// <c>data.refusal</c>, an update or a stop outranks a wrong build, the connection is
    /// closed after it, and no refused relay is ever admitted.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The design's "Settings travel as arguments and over the pipe"</b>: the
    /// background answers with its own build and pid, or refuses, with a sentence for
    /// each: a different build, a different data root, or an update installing; and the
    /// background's "stopping" beside them. The relay hands the sentence to the model,
    /// and reads the kind to know an update from the rest.
    /// </para>
    /// <para>
    /// <b>The positive control is a root spelled another way</b>, upper case and with a
    /// trailing separator, which is the same root by its key and is served.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-09</b> against a background that judged the build before
    /// its own state, which answered a relay of an older build with the build's sentence
    /// while an update was installing.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // ⚠️ No Start Menu advice since the texts polish of 2026-10-10, page #154
        // (previously it went on "Starting BrowserAI from the Start Menu starts the
        // installed version's background."): this background is running, and a person's
        // start only asks it for a page.
        await Assert.That(Sentence(build)).DoesNotContain("Start Menu");

        var root = await RefusedAsync(rig, rig.Hello(dataRoot: elsewhere.Path));

        await Assert.That(Kind(root)).IsEqualTo(RelayProtocol.RefusedForTheDataRoot);
        await Assert.That(Sentence(root)).Contains(rig.Identity.DataRoot);
        await Assert.That(Sentence(root)).Contains(elsewhere.Path);

        // And the data root for what it is, the same page, #155 (previously "This
        // background keeps its sessions under ...", and "'no data root'" in quotes): it
        // holds the browsers, the session index and the log, not the sessions.
        await Assert.That(Sentence(root)).StartsWith($"This background serves the data root '{rig.Identity.DataRoot}', and the client's BrowserAI was registered for '{elsewhere.Path}'");

        var none = await RefusedAsync(rig, BackgroundPipeClient.Hello(BackgroundServerRig.Build, dataRoot: null, rig.Clock.GetUtcNow()));

        await Assert.That(Kind(none)).IsEqualTo(RelayProtocol.RefusedForTheDataRoot);
        await Assert.That(Sentence(none)).EndsWith("and the client's BrowserAI was registered for no data root, so it is not served here.");

        // The positive control: the same root in another spelling is served.
        using (var sameRoot = await rig.ConnectAsync())
        {
            await sameRoot.SendAsync(rig.Hello(dataRoot: rig.Identity.DataRoot.ToUpperInvariant() + Path.DirectorySeparatorChar));

            var served = await sameRoot.NextAsync();

            await Assert.That(served.Result).IsNotNull().Because(served.Text);

            // Its handshake's answer says the roster took it, so the wait below is for
            // its leaving and not for its arrival.
            _ = await sameRoot.InitializeAsync();
        }

        await BackgroundServerRig.WaitUntilAsync(() => rig.Roster.Count is 0, "the roster still holds the relay that was served and has gone");

        // An update outranks the build, so a relay of another build is told the update.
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
    /// A relay that connects after an install has begun, while the update still ends the
    /// relays and closes the sessions, is refused with the update; and once the hand-over has
    /// failed and the background serves on, a relay is served again.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The product's own update core and verbs</b>, over this background's roster: only the
    /// package, the hand-over that fails and the sessions are doubles, and the sessions'
    /// close waits for the arm, which holds the install between its first step and its
    /// hand-over for as long as the arm needs.
    /// </para>
    /// <para>
    /// Without the core's word that an install begins the late relay is greeted and admitted,
    /// so the arm fails on <c>RefusedAsync</c>'s first assertion: the answer carries no
    /// <c>error</c>.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // A relay in the middle of its countdown holds the update, so the person installs it.
        using var held = await rig.ConnectARelayAsync(update.Clock.GetUtcNow() + RelayConstants.IdleCountdown);

        await updates.StartAsync();
        update.Settle();
        await BackgroundServerRig.WaitUntilAsync(() => update.EventsStartingWith("toast ready").Count is 1, "the update never came to wait for the relay");

        var installing = updates.InstallNowAsync(Version, CancellationToken.None);

        while ((await held.NextAsync()).Method is not RelayProtocol.End)
        {
        }

        held.Dispose();
        await sessions.Closing.WaitAsync(TestDefaults.InProcessHang);
        await BackgroundServerRig.WaitUntilAsync(() => rig.Roster.Count is 0, "the roster still holds the relay the update ended");

        // Between the relays' end and the hand-over: nobody would tell this one to end.
        var late = await RefusedAsync(rig, rig.Hello());

        await Assert.That(Kind(late)).IsEqualTo(RelayProtocol.RefusedForAnUpdate);

        sessions.Close();

        await Assert.That(await installing.WaitAsync(TestDefaults.InProcessHang)).Contains("could not be handed to the installer");
        await Assert.That(verbs.State).IsEqualTo(BackgroundState.Serving);

        using var after = await rig.ConnectARelayAsync();

        await Assert.That(rig.Roster.Count).IsEqualTo(1);
    }

    /// <summary>
    /// A person's <c>show</c> is answered with the address the background's page hands
    /// out, a refusal with the page's own sentence, a <c>stop</c> calls the background's
    /// stop, and anything else first is refused; each is answered once and closed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>D13 a and the uninstall hook</b>: a person's start hands over <c>show</c> and
    /// opens the address it gets back; the uninstall hook asks the background to stop
    /// through its pipe. A first message that is a notification asks nothing and is
    /// closed with no answer, since there is no id to answer.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-09</b> against a background that answered a stop and never
    /// stopped.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // A stop is answered, and the background's stop has run by the time the
        // connection closes.
        var stop = await AskAsync(rig, BackgroundPipe.Stop, parameters: null);

        await Assert.That((bool?)stop.Result?["stopping"]).IsTrue().Because(stop.Text);
        await Assert.That((int?)stop.Result?["pid"]).IsEqualTo(Environment.ProcessId);
        await Assert.That(rig.Verbs.Stops).IsEqualTo(1);

        // Anything else first is refused, by name.
        var unknown = await AskAsync(rig, BackgroundPipe.MethodPrefix + "what-is-this", parameters: null);

        await Assert.That((int?)unknown.Error?["code"]).IsEqualTo(-32601).Because(unknown.Text);
        await Assert.That(Kind(unknown)).IsEqualTo("method");

        // A notification first asks nothing: closed, with no answer and no verb called.
        using (var notifier = await rig.ConnectAsync())
        {
            await notifier.SendAsync($$"""{"jsonrpc":"2.0","method":"{{BackgroundPipe.Show}}"}""");

            await Assert.That(await notifier.ClosedAsync()).IsTrue();
        }

        await Assert.That(rig.Verbs.Pages.Count).IsEqualTo(3);
        await Assert.That(rig.Verbs.Stops).IsEqualTo(1);
    }

    /// <summary>
    /// A stop is done although its asker has closed the pipe without reading the answer.
    /// </summary>
    /// <remarks>
    /// The background reads the question only once the asker has gone, over the seam that holds
    /// a conversation back, so its answer always meets a closed pipe. Red against a background
    /// that stopped once its answer was written: the write threw, the connection was dropped and
    /// the background ran on, as one did on a scratch install on 2026-12-26.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        await BackgroundServerRig.WaitUntilAsync(() => rig.Verbs.Stops > 0 || rig.Logs.Records.Any(record => record.EventId.Id is 5), "the background neither stopped nor dropped the connection");

        var said = string.Join(" | ", rig.Logs.Records.Select(record => record.Message));

        await Assert.That(rig.Verbs.Stops).IsEqualTo(1).Because(said);
        await Assert.That(said).Contains("before the answer to its stop was written").And.DoesNotContain("The background goes on serving the others");
    }

    /// <summary>
    /// A connection that never sends its first message, and one that sends half of it,
    /// hold up no other: a person's start and a relay are both served while they wait,
    /// the half-sent one is served once it is finished, and the silent one is refused when
    /// the first message's bound runs out, and closed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The listener hands every connection to a task of its own</b> and makes the
    /// next instance first, so nothing one connection does or fails to do reaches
    /// another. A listener that read each first message itself would serve the second
    /// start only after the first had given up.
    /// </para>
    /// <para>
    /// <b>The silent one is refused when <see cref="BackgroundServer.FirstFrameBound"/>
    /// runs out, on the rig's clock</b>, which only this arm moves and moves last, so the
    /// other connections are served while the bound has not moved at all. <i>Corrected
    /// 2026-10-11, 34 d (previously "The silent one is closed at
    /// BackgroundServer.FirstFrameBound, a hang detector of the product's own, and the wait
    /// for that close is the suite's TestDefaults.InProcessHang: nothing asserts how soon it
    /// came. The other answers have to arrive within that bound of the silent connection's
    /// accept, which they do by several orders of magnitude.")</i>: the bound is the relay's
    /// hold since that day, 150 s, and the silent connection is answered with a refusal
    /// before it is closed.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-09</b> against a listener that served each connection on
    /// the listener's own thread before accepting the next: the half-sent first message
    /// could no longer be finished, because the background had given up on it while the
    /// start behind it waited.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // The one that never wrote anything is refused when the bound runs out, and closed.
        rig.Clock.Advance(BackgroundServer.FirstFrameBound);

        var refused = await silent.NextAsync();

        await Assert.That(Kind(refused)).IsEqualTo("firstMessage").Because(refused.Text);
        await Assert.That(await silent.ClosedAsync()).IsTrue();
        await Assert.That(rig.Verbs.Pages.Count).IsEqualTo(2);
    }

    /// <summary>
    /// The background waits for a connection's first message as long as a relay waits before
    /// it calls a background hung, and a first message that comes one tick before that runs
    /// out is served as any other.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>34 d, the maintainer's decision, in his words verbatim <i>"24 d"</i>, which he
    /// meant as 34 d</b>: a connection whose first message is slow is answered with a
    /// refusal and not with silence, and the background waits for that message for
    /// <see cref="RelayConstants.HangBound"/>. ⚠️ <i>Corrected 2026-12-28 (previously "as long
    /// as the relay holds a call, <c>RelayConstants.HoldBound</c>")</i>: a relay holds a call
    /// for 45 s since the maintainer's 250, and the 150 s he decided stay. This arm holds the
    /// wait. Until 2026-10-11 the bound was a number of its own, 10 s, and a connection that
    /// missed it was closed without a word, which the row of <c>internals/HAZARDS.md</c> that names
    /// <see cref="EachRefusalCarriesItsSentenceAndItsKindAndNoRefusedRelayIsAdmitted"/>
    /// reads as the cause of that arm's two reds, not reproduced alone.
    /// </para>
    /// <para>
    /// <b>The bound runs on the rig's clock</b>, which only this arm moves, so nothing here
    /// waits on the machine: the arm reads the moment the background armed for the
    /// connection, and moves the clock to one tick short of it.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-11</b> against the background as it was, at the commit that
    /// added this arm and no fix: <i>"Expected to be equal to 00:02:30 but received
    /// 00:00:10"</i>.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AFirstMessageIsWaitedForAsLongAsABackgroundMayBeSilent()
    {
        await using var rig = await BackgroundServerRig.StartAsync(boundOnTheClock: true);

        using var late = await rig.ConnectAsync();

        await rig.FirstMessageBoundsArmedAsync(1);

        // The bound is the relay's for a silent background, to the tick.
        await Assert.That(rig.Clock.UntilTheNewestTimerFires()).IsEqualTo(RelayConstants.HangBound);

        // One tick short of it the connection is still open, and its first message is
        // served.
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
    /// A connection whose first message has not come when the bound runs out, whether it
    /// sent part of one or nothing, is answered with a refusal that carries a kind and a
    /// sentence and is closed after it, and the background's log says so of each.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>34 d, the refusal</b>: until 2026-10-11 such a connection was closed with no frame
    /// and no line. Both reds of
    /// <see cref="EachRefusalCarriesItsSentenceAndItsKindAndNoRefusedRelayIsAdmitted"/> met a
    /// close of that shape, <i>"The background closed this connection with no further
    /// frame."</i>, and nothing in either said which side had waited. The refusal answers no
    /// request, so its id is null, as JSON-RPC answers a request whose id it could not read.
    /// </para>
    /// <para>
    /// <b>The bound runs on the rig's clock</b>, and the arm moves it by the product's own
    /// bound, <see cref="BackgroundServer.FirstFrameBound"/>, so it holds the refusal
    /// whatever that bound is.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-11</b> against the background as it was, at the commit that
    /// added this arm and no fix: its silent connection met <i>"The background closed this
    /// connection with no further frame."</i>
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

            // An id, and a null one: the refusal answers no request.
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
    /// A client's frame that holds what .NET hands over to nobody, half of a surrogate pair or
    /// one key twice, ends no relay's connection: each call is answered, nothing stays counted
    /// as in flight, and the next call is served.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-12-26</b>, for a cancellation whose <c>requestId</c> was half a character:
    /// the relay passes a client's frame on as it was written, and what the pump read of it
    /// threw outside everything that catches, so the connection closed and every call the
    /// client had running was answered as interrupted. The pump reads a call's metadata for the
    /// thread it names and a cancellation for the call it names, and each of them is here.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // And the pump reads on: an ordinary call is served.
        var listed = await relay.RequestAsync("tools/call", new JsonObject { ["name"] = "browserai_list", ["arguments"] = new JsonObject { ["directory"] = await ScratchRoot.PathAsync() } });

        await Assert.That(listed.IsToolError).IsFalse().Because(listed.Text);
        await Assert.That(listed.Result).IsNotNull().Because(listed.Text);
    }

    /// <summary>
    /// A second background on the same pipe name fails as it is made, with the access
    /// denied that <c>FILE_FLAG_FIRST_PIPE_INSTANCE</c> answers, and the first serves on;
    /// once the first has gone, the name can be taken again.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The one-background rule, beside the task's own <c>IgnoreNew</c> (S a)</b>: the
    /// name is taken in the constructor, so a second background fails before it has
    /// served anybody, and <c>Program.RunTheBackgroundAsync</c> reads exactly this
    /// <c>HResult</c> to exit quietly.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-09</b> against a pipe created without the first-instance
    /// flag, where the second constructor took the name beside the first.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // The positive control: with the first gone, the name is free again.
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
    /// The roster hears a relay's activity and its withdrawn yes, each told to the update
    /// core at once and the second by the relay's name; what else of BrowserAI's own the
    /// relay sends goes no further than the link.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>H1 and U1</b>: a relay's countdown holds an update, and the relay tells the
    /// background each time it moves; <b>RESOLUTIONS 13</b>: a relay that said yes and
    /// then heard from its client withdraws it, and the update core must know which.
    /// </para>
    /// <para>
    /// <b>No arm waits on the clock</b>: a <c>tools/list</c> sent after a notification is
    /// answered by the MCP server only after the link has handled the notification,
    /// because the link reads the relay's frames in order and hands the roster each
    /// notice before it reads the next.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-09</b> against a roster that recorded a withdrawn yes as
    /// activity and never told the update core which relay withdrew.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheRosterHearsARelaysActivityAndAWithdrawnYesAndNothingElseOfItsOwnGoesFurther()
    {
        await using var rig = await BackgroundServerRig.StartAsync();

        var greeted = rig.Clock.GetUtcNow() + RelayConstants.IdleCountdown;
        using var relay = await rig.ConnectARelayAsync(greeted);
        var id = rig.OnlyRelay().Id;
        var told = rig.Changes;

        // Activity moves the countdown, and the update core is told.
        var moved = greeted + RelayConstants.IdleCountdown;

        await relay.SendAsync(Notification(RelayProtocol.Activity, moved));
        _ = await relay.ListAsync();

        await Assert.That(rig.OnlyRelay().IdleAt).IsEqualTo(moved);
        await Assert.That(rig.Changes).IsGreaterThan(told);
        await Assert.That(rig.Withdrawn).IsEmpty();

        // A withdrawn yes is told by the relay's name, and moves the countdown too.
        var withdrawn = moved + RelayConstants.IdleCountdown;

        await relay.SendAsync(Notification(RelayProtocol.Withdraw, withdrawn));
        _ = await relay.ListAsync();

        await Assert.That(string.Join(" | ", rig.Withdrawn)).IsEqualTo(id);
        await Assert.That(rig.OnlyRelay().IdleAt).IsEqualTo(withdrawn);

        // A notification of BrowserAI's own that the background does not read is
        // dropped, and a request is refused by the link itself.
        await relay.SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = BackgroundPipe.MethodPrefix + "something-new", ["params"] = new JsonObject() }.ToJsonString());

        var refused = await relay.RequestAsync(BackgroundPipe.MethodPrefix + "what-is-this", parameters: null);

        await Assert.That((int?)refused.Error?["code"]).IsEqualTo(-32601).Because(refused.Text);
        await Assert.That(Sentence(refused)).Contains("does not serve");

        // And the MCP server behind the link goes on answering.
        var list = await relay.ListAsync();

        await Assert.That(list.Result).IsNotNull().Because(list.Text);
        await Assert.That(rig.Withdrawn.Count).IsEqualTo(1);
    }

    /// <summary>
    /// The update core's question, <i>ready to end?</i>, travels on the relay's own
    /// connection under an id of the background's, and the relay's answer is read as it
    /// gave it: a yes, a no with a call in flight, and an error, which is a no.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>RESOLUTIONS 13</b>: the background asks every relay before it installs, and the
    /// answer is the relay's, read here and never judged.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-09</b> against a roster that read the relay's
    /// <c>ready</c> the wrong way round.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // A relay the roster does not hold is a no at once, and nothing is sent.
        var unknown = await rig.Roster.AskReadyToEndAsync("no-such-relay", NextVersion, hang.Token);

        await Assert.That(unknown).IsEqualTo(new RelayReadiness(Ready: false, rig.Clock.GetUtcNow(), CallInFlight: false));

        // And the answers went to the roster and not to the MCP server: the next frame
        // is the answer to the list asked now.
        var list = await relay.ListAsync();

        await Assert.That(list.Result).IsNotNull().Because(list.Text);
    }

    /// <summary>
    /// The update core's call-off and its end reach the relay as notifications carrying
    /// the version, and the end is done only once the relay has closed its connection.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>RESOLUTIONS 13 and H1</b>: called off, every relay goes back to normal; ended,
    /// each answers what it holds and closes its end, and the background waits for that,
    /// within the update core's own bound.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-09</b> against a roster whose end was done the moment the
    /// relays had been told.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
        var list = await relay.ListAsync();

        await Assert.That(list.Result).IsNotNull().Because(list.Text);
        await Assert.That(ending.IsCompleted).IsFalse().Because("the end was done while the relay was still connected");

        // The relay closes its end, and the end is done.
        relay.Dispose();

        await ending.WaitAsync(TestDefaults.InProcessHang);
        await BackgroundServerRig.WaitUntilAsync(() => rig.Roster.Count is 0, "the roster still holds a relay the end let go");
    }

    /// <summary>
    /// What a relay the update tells to end drove records the update as its reason when
    /// its connection closes, and a relay that goes on its own still lets its session go
    /// as its client's going.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-10-10 for the texts review's #24</b>, the reader's refinement: an
    /// update ends every relay before it closes the sessions, and a session with no
    /// browser up is let go the moment its relay's connection closes, which recorded
    /// <i>because the client driving it went away</i> about a client that had not gone.
    /// The positive control is a relay that does go on its own, whose session still says
    /// so.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-10</b> against the background's relay connection without
    /// its <c>EndsFor</c>: the session the update's end let go recorded
    /// <see cref="SessionCloseCause.Released"/>.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ARelayTheUpdateEndsLeavesWhatItDroveRecordingTheUpdate()
    {
        await using var rig = await BackgroundServerRig.StartAsync();

        // ---- The control: a relay that goes on its own.
        var gone = Path.Combine(rig.Sessions.Root, "let-go-when-its-relay-went");

        using (var leaving = await rig.ConnectARelayAsync())
        {
            var opened = await leaving.RequestAsync("tools/call", Init(gone));

            await Assert.That(opened.IsToolError).IsFalse().Because(opened.ToolText);
        }

        await BackgroundServerRig.WaitUntilAsync(() => rig.Host.Sessions.Find(gone) is null, "the session of a relay that went was never let go");

        await Assert.That((await SessionLock.ReadRecordAsync(SessionPath.For(gone)))!.LastClose!.Value.Cause).IsEqualTo(SessionCloseCause.Released);

        // ---- The relay the update ends.
        var ended = Path.Combine(rig.Sessions.Root, "let-go-when-the-update-ended-its-relay");

        using var relay = await rig.ConnectARelayAsync();

        var init = await relay.RequestAsync("tools/call", Init(ended));

        await Assert.That(init.IsToolError).IsFalse().Because(init.ToolText);

        using var hang = new CancellationTokenSource(TestDefaults.InProcessHang);
        var ending = rig.Roster.EndAllAsync(NextVersion, now: true, hang.Token);

        var end = await relay.NextAsync();

        await Assert.That(end.Method).IsEqualTo(RelayProtocol.End);

        // The relay answers what it holds and closes its end, as the end asks.
        relay.Dispose();

        await ending.WaitAsync(TestDefaults.InProcessHang);
        await BackgroundServerRig.WaitUntilAsync(() => rig.Host.Sessions.Find(ended) is null, "the session of the relay the update ended was never let go");

        var close = (await SessionLock.ReadRecordAsync(SessionPath.For(ended)))!.LastClose!;

        await Assert.That(close.Value.Cause).IsEqualTo(SessionCloseCause.Updating);
        await Assert.That(CloseReasons.Of(close)).EndsWith("to install an update.");
    }

    /// <summary>
    /// A relay whose connection fails in a way other than a broken pipe keeps no relay
    /// after it from being told to end, and a call-off that cannot reach it is recorded.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Found by a reading of the code on 2026-10-09</b>, and closed
    /// 2026-10-10 with the maintainer's 9 a: the end caught only an
    /// <see cref="IOException"/> for each relay, so a link already disposed stopped the
    /// loop, and the call-off discarded what it started, so a failure was never seen.
    /// The failing relay here is a double of the roster's own seam,
    /// <see cref="IRelayLink"/>, which throws what a link whose lock was disposed under
    /// it throws; the relay after it is a real one, over the background's pipe.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-10</b> against the roster as it was: the end faulted with
    /// the double's exception before it reached the real relay, and the call-off wrote
    /// no record.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ARelayWhoseLinkFailsKeepsNoOtherFromBeingToldToEnd()
    {
        await using var rig = await BackgroundServerRig.StartAsync();

        // First in the roster's order, ahead of the relay the background accepts next.
        var failing = new FailingRelayLink(new ObjectDisposedException("the failing relay's connection"));
        var greeting = new RelayGreeting("4343-1", 4343, null, BackgroundPipeClient.ClientName, BackgroundPipeClient.ClientVersion, BackgroundPipeClient.Folder, RelayReconnect.McpReconnect);

        rig.Roster.Add(greeting, failing, rig.Clock.GetUtcNow());

        using var relay = await rig.ConnectARelayAsync();

        // The call-off: the real relay hears it, and the one that could not is recorded.
        rig.Roster.CallOff(NextVersion);

        var calledOff = await relay.NextAsync();

        await Assert.That(calledOff.Method).IsEqualTo(RelayProtocol.CalledOff);
        await Assert.That(failing.Told).IsEqualTo(1);
        await Assert.That(rig.Logs.Records.Count(record => record.EventId.Id is 31 && record.Message.Contains(greeting.Id, StringComparison.Ordinal)))
            .IsEqualTo(1).Because("a call-off that could not reach a relay was never seen");

        // The end: the failing relay costs itself alone, and the real one is told.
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

    /// <summary>
    /// A connection the background accepts while it stops is waited for before the stop
    /// is done, and is closed by then.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Found by a reading of the code on 2026-10-09</b>, and closed
    /// 2026-10-10 with the maintainer's 9 a: the stop took its list of connections and
    /// only then joined the listener, so a connection the listener had accepted in
    /// between was not on the list and ran on past the stop's own events.
    /// </para>
    /// <para>
    /// <b>The listener is held by the product's seam</b>,
    /// <see cref="BackgroundServer.Accepted"/>, between taking the connection and serving
    /// it, until the stop is waiting for the listener: the one moment that ordering is
    /// about. The stop's own record says how many connections it waits for, which is
    /// what the order decides.
    /// </para>
    /// <para>
    /// <b>The stop is awaited since 2026-10-11</b>, the maintainer's decision 54: it awaits
    /// the listener, so the stop that has begun and not ended is waiting for the
    /// listener the seam holds, which the arm asserts before it lets the seam go.
    /// <i>Corrected that day (previously "The stop runs on a thread of its own, because it
    /// joins the listener thread and blocks there", with the thread's state read for the
    /// wait).</i>
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-10</b> against a stop that took its list before it joined
    /// the listener, which waited for none.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AConnectionAcceptedWhileTheBackgroundStopsIsWaitedFor()
    {
        var accepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var counted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // ⚠️ The conversation is held open by BackgroundServer.Serving since 2026-10-13, until
        // the stop has taken its list: let go, it read its first message under the stop's
        // cancelled token and ended at once, and whether the stop found it still open was the
        // scheduler's, and the arm went red on it twice, on 2026-10-12 and on 2026-10-13.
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
            // The stop has stopped the listener's loop and awaits the listener the seam
            // is holding, so it has begun and cannot end.
            stopping = rig.Server.DisposeAsync().AsTask();

            await Assert.That(stopping.IsCompleted).IsFalse().Because("the stop must wait for the listener the seam holds");
        }
        finally
        {
            _ = release.TrySetResult();
        }

        // The stop writes how many connections it waits for once it has its list, and the
        // held conversation is let go then, or once the hang detector has run out, which the
        // line below then says.
        await StopLineWrittenAsync(rig);
        _ = counted.TrySetResult();

        await stopping.WaitAsync(TestDefaults.InProcessHang);

        var waited = rig.Logs.Records.Where(record => record.EventId.Id is 9).Select(record => record.Message).ToList();

        await Assert.That(string.Join(" | ", waited))
            .IsEqualTo("The background's pipe is closed; it waits for 1 open connection(s) to end before it stops.");
        await Assert.That(await client.ClosedAsync()).IsTrue();
    }

    /// <summary>
    /// A client that opened the pipe and closed it again before the listener waited for one
    /// is taken as the connection it was, and every client after it is served.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Windows answers the wait with 232 then</b> (<see cref="NamedPipes.ErrorNoData"/>),
    /// which ended the listener until 2026-12-28: the background ran on with its sessions, and
    /// no relay, start or uninstall reached it again. The moment is small and is met by a
    /// program that only checks that the pipe exists, so the arm makes it: the client comes
    /// and goes while the pipe has its name and nothing waits on it yet.
    /// </para>
    /// <para>
    /// Without the repair the listener is over before the second client asks, and its open
    /// fails with <c>Win32 error 2</c>.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AClientThatLeftBeforeTheListenerWaitedKeepsNoOtherOut()
    {
        var gone = -1;

        await using var rig = await BackgroundServerRig.StartAsync(beforeItAccepts: name =>
        {
            using var client = NamedPipes.OpenClient(name, out gone);
        });

        await Assert.That(gone).IsEqualTo(0).Because("the client that left must have connected first");

        using var relay = await rig.ConnectARelayAsync();

        await Assert.That(rig.Roster.Count).IsEqualTo(1);
        await Assert.That(rig.Logs.Records.Count(record => record.Message.StartsWith("The background could not take a connection", StringComparison.Ordinal))).IsEqualTo(0)
            .Because("a client that came and went is no failure of the listener");
    }

    /// <summary>
    /// An instance of the pipe Windows refuses to make ends nothing: the client that had
    /// connected is served once the next try makes one, and so is every client after it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The refusal is planted through <see cref="BackgroundServer.NextInstance"/></b>, twice
    /// in a row, because nothing on a healthy machine makes Windows refuse one, and the wait
    /// before each new try runs on the rig's clock, which only the arm moves. Two refusals
    /// are one line in the log.
    /// </para>
    /// <para>
    /// Without the repair the first refusal ends the listener and drops the client with it, so
    /// no timer is ever armed and the arm fails on the wait for the first new try.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        await BackgroundServerRig.WaitUntilAsync(() => rig.Roster.Count is 2, "the roster never held both relays");
        await Assert.That(rig.Logs.Records.Count(record => record.Message.StartsWith("The background could not take a connection", StringComparison.Ordinal))).IsEqualTo(1)
            .Because("a run of refusals is one line");
    }

    /// <summary>Waits until the stop has written how many connections it waits for, bounded by the in-process hang detector.</summary>
    /// <param name="rig">The rig.</param>
    /// <returns>The wait.</returns>
    private static async Task StopLineWrittenAsync(BackgroundServerRig rig)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();

        while (!rig.Logs.Records.Any(record => record.EventId.Id is 9) && waited.Elapsed < TestDefaults.InProcessHang)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }
    }

    /// <summary>
    /// The stop's wait counts only the connections still open, and with none open it
    /// writes no line.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Round 2 of the texts review, 2026-10-10, #190.</b> The line was written on every
    /// stop, so a stop with no connection read <i>it waits for the 0 connection(s) on its
    /// list</i>; and the list drops a connection that has ended only when the next one is
    /// accepted, so a relay that had come and gone was counted as one still waited for.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-10</b> against the stop that counted its whole list: the first
    /// rig wrote the 0, and the second wrote the 1 for a connection that had ended. The
    /// second was watched red on its own, against a stop that kept the guard on none and
    /// counted the whole list, since an arm stops at its first failed assertion.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        await BackgroundServerRig.WaitUntilAsync(() => rig.Server.OpenConnections is 0, "the relay's connection never ended after its client closed it");

        await rig.Server.DisposeAsync();

        var counted = rig.Logs.Records.Where(record => record.EventId.Id is 9).Select(record => record.Message).ToList();

        await Assert.That(string.Join(" | ", counted)).IsEmpty();
    }

    /// <summary>
    /// A <c>tools/call</c> is in flight from the moment the link reads it until its answer
    /// goes out, or until the client cancels it, whichever comes first.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>H1</b>: a relay with a call in flight holds an update, so the update core must
    /// read it while the call runs and not after. The calls here are held by the
    /// session's own double until the arm lets them go, so the count is read while they
    /// are genuinely running; MCP has a cancelled request go unanswered, which is why a
    /// cancellation ends the count by itself.
    /// </para>
    /// <para>
    /// <b>Every read is behind a barrier</b>: a <c>tools/list</c> sent after a frame is
    /// answered only after the link has counted that frame.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-09</b> against a link that never uncounted a call when its
    /// answer went out.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        // The holds are let go before the background and its sessions are disposed,
        // which is the order the declarations above give.
        try
        {
            using var relay = await rig.ConnectARelayAsync();

            var directory = Path.Combine(sessions.Root, "held-calls");
            var opened = await relay.RequestAsync("tools/call", Init(directory));

            await Assert.That(opened.IsToolError).IsFalse().Because(opened.ToolText);
            await Assert.That(rig.OnlyRelay().CallInFlight).IsFalse().Because("the call that opened the session was answered");

            // A call the session's child holds is in flight while it is held...
            await relay.SendAsync(Call("held-1", directory, "browser_navigate"));
            _ = await relay.ListAsync();

            await Assert.That(rig.OnlyRelay().CallInFlight).IsTrue();
            await Assert.That(rig.Roster.Read().Single().CallInFlight).IsTrue();

            // ...and not once its answer has gone out.
            navigate.SetResult();

            var (answer, _) = await relay.AnswerToAsync("held-1");

            await Assert.That(answer.IsToolError).IsFalse().Because(answer.ToolText);
            await Assert.That(rig.OnlyRelay().CallInFlight).IsFalse().Because("the call was answered and is still counted");

            // A cancelled call stops counting at its cancellation, answered or not.
            await relay.SendAsync(Call("held-2", directory, "browser_snapshot"));
            _ = await relay.ListAsync();

            await Assert.That(rig.OnlyRelay().CallInFlight).IsTrue();

            await relay.SendAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"held-2","reason":"the suite"}}""");
            _ = await relay.ListAsync();

            await Assert.That(rig.OnlyRelay().CallInFlight).IsFalse().Because("the client cancelled the call and it is still counted");
        }
        finally
        {
            // Nothing may stay held past the arm, whatever it asserted.
            _ = navigate.TrySetResult();
            _ = snapshot.TrySetResult();
        }
    }

    /// <summary>
    /// A client that left with every call answered no longer drives its session from the
    /// moment its connection closes, so the next client's call takes the session over while
    /// the last call's outcome still waits for the session's store.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-12-26</b>, after a full run in which the relay a client started next was
    /// refused with <i>is driving it right now</i> about a relay whose process had ended. A
    /// call's outcome is written after its answer has gone out, and the background counted
    /// the client as there until that write was done, which a busy disk holds up.
    /// </para>
    /// <para>
    /// <b>The write lock the arm holds on the session's store stands in for that disk</b>: it
    /// is taken while the child holds the call, so the call's own row is there, its answer
    /// goes out, and its outcome waits. Nothing here is timed: the arm waits until the
    /// connection counts as ended and only then sends the next client's call.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-12-26</b> against a link that said nothing when its relay left:
    /// the connection counted as open until the outcome's own wait for the store had run
    /// out, 2 min 17 s into the arm, and by then the session was let go of as any other.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
            await BackgroundServerRig.WaitUntilAsync(() => sessions.SessionChildren.Single().ToolCallsReceived.Contains("browser_navigate"), "the last call never reached the session's child");

            using var store = SqliteDatabase.OpenForWriting(SessionPath.For(directory).DataFile);

            store.Execute("BEGIN IMMEDIATE;");
            navigate.SetResult();

            var (last, _) = await leaving.AnswerToAsync("last");

            await Assert.That(last.IsToolError).IsFalse().Because(last.ToolText);

            leaving.Dispose();

            await BackgroundServerRig.WaitUntilAsync(() => !left.IsOpen, "a client that left with every call answered still counts as driving its session while its last call's outcome waits for the store");

            // ⚠️ Corrected 2026-12-28 (previously the session stayed attached to the client that
            // left until the outcome was written, "so the connection's whole end, which lets the
            // session go, has not come"): the connection ends when its client goes, whatever
            // still runs, so the session is nobody's while the outcome waits.
            await BackgroundServerRig.WaitUntilAsync(() => session.AttachedTo is null, "a client that left goes on driving its session until its last outcome is written");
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
    /// A client that goes while a call of its is running leaves the roster at once and its
    /// session to the next client, whose call on it is served; and with nobody there the
    /// session's own countdown runs, closes the browser under the call, and lets the session
    /// go.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-12-28, finding 1 of the reading of 2.1.0 that day.</b> The MCP server's end
    /// waits for every handler, and a page's script has no limit of its own, so a client that
    /// went while one ran kept its session, its browser and its connection for as long as the
    /// script lasted: the next conversation was told that another one was driving the session,
    /// which was false, and no automatic update installed any more.
    /// </para>
    /// <para>
    /// <b>The call here is never answered</b>, so what the arm sees is what comes of the client
    /// alone.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
        await BackgroundServerRig.WaitUntilAsync(() => sessions.SessionChildren.Single().ToolCallsReceived.Contains("browser_navigate"), "the call never reached the session's child");

        var session = rig.Host.Sessions.Find(directory)!;

        await Assert.That(session.Idle!.ClosesAt).IsNull().Because("a call that runs holds the countdown while its client is there");

        leaving.Dispose();

        await BackgroundServerRig.WaitUntilAsync(() => rig.Roster.Count is 1, "a client that went is on the roster for as long as its call runs");
        await BackgroundServerRig.WaitUntilAsync(() => session.IsDetached, "the session counts as driven by a client that went");
        await Assert.That(session.Idle!.ClosesAt).IsNotNull().Because("nobody is there and the call holds the countdown");

        // An update reads the countdown and no relay but the one that is there.
        await Assert.That(new BackgroundSessions(rig.Host).Countdowns().Single().ClosesAt).IsEqualTo(clock.GetUtcNow() + session.Idle!.Period);
        await Assert.That(rig.OnlyRelay().CallInFlight).IsFalse();

        await next.SendAsync(Call("taken-over", directory, "browser_snapshot"));

        var (served, _) = await next.AnswerToAsync("taken-over");

        await Assert.That(served.IsToolError).IsFalse().Because(served.ToolText);

        // And the next goes as well, so the countdown runs out with the call still running.
        next.Dispose();
        await BackgroundServerRig.WaitUntilAsync(() => session.IsDetached, "the session counts as driven by a client that went");
        clock.Advance(session.Idle!.Period);
        await BackgroundServerRig.WaitUntilAsync(() => rig.Host.Sessions.HeldCount is 0, "the countdown ran out under a call nobody can want any more, and the session is held");

        // The browser's close ended the call, and its row says that it failed.
        var row = (await RecordedSession.LogOfAsync(directory)).Single(entry => entry.Tool is "browser_navigate");

        await Assert.That(row.Outcome).IsEqualTo(SessionStore.Failed);
    }

    /// <summary>
    /// A client that goes while its call is still starting the browser leaves a session with no
    /// browser up, which is not let go under the call; and once the call is done with no
    /// browser there after all, it is.
    /// </summary>
    /// <param name="headed">Whether the session's window is visible, which is looked at as well as counted down.</param>
    /// <returns>The assertion task.</returns>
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
        await BackgroundServerRig.WaitUntilAsync(() => sessions.SessionChildren.Single().ToolCallsReceived.Contains("browser_navigate"), "the call never reached the session's child");

        var session = rig.Host.Sessions.Find(directory)!;

        await Assert.That(session.BrowserIsOpen).IsFalse();
        leaving.Dispose();

        // Written once everything the client drove has been judged.
        await BackgroundServerRig.WaitUntilAsync(() => rig.Logs.Records.Any(static record => record.Message.Contains(" disconnected; ", StringComparison.Ordinal)), "the client's end was never judged");
        await Assert.That(rig.Host.Sessions.HeldCount).IsEqualTo(1).Because("the session was let go under the call that starts its browser");

        clock.Advance(LiveSession.DetachedWindowLook);
        await Assert.That((await next.RequestAsync("tools/list", [])).Result).IsNotNull();
        await Assert.That(session.IsDetached).IsTrue();
        await Assert.That(rig.Host.Sessions.HeldCount).IsEqualTo(1).Because("the look at its window let the session go under the call");

        started.SetResult();
        await BackgroundServerRig.WaitUntilAsync(() => !session.HasACallRunning, "the call was let go and still runs");

        var row = (await RecordedSession.LogOfAsync(directory)).Single(static entry => entry.Tool is "browser_navigate");

        await Assert.That(row.Outcome).IsEqualTo(SessionStore.Successful);

        // No browser after all, so the next look, or the countdown of a hidden one, ends it.
        clock.Advance(headed ? LiveSession.DetachedWindowLook : session.Idle!.Period);
        await BackgroundServerRig.WaitUntilAsync(() => rig.Host.Sessions.HeldCount is 0, "a session with no browser, no call and no client is held");
    }

    /// <summary>
    /// A call that reaches its session only after its client has gone goes on, and leaves the
    /// session nobody's: the detach at that client's end is past, so a session attached here
    /// would count as driven for ever.
    /// </summary>
    /// <returns>The assertion task.</returns>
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

        // While somebody drives it, that is what the call is told, as ever.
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
    /// The sessions page reads the background and every relay from memory: the background
    /// with the sessions it holds, each relay with its client and its folder and the
    /// sessions its client drives; and a relay is not closed from the page.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The design's "What moves", 2026-10-08</b>: the tab reads sessions and connections
    /// in memory, so no process needs a pipe of its own to be described. The background
    /// stands where the session host stood, and each relay where a front stood, with its
    /// client's name and folder and no session of its own; the page draws a session under
    /// the relay its client drives it through.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-09</b> against a page that described the background and
    /// left every relay out.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        await Assert.That(snapshot.Servers.Count).IsEqualTo(2).Because(string.Join(" | ", snapshot.Servers.Select(server => server.Marker)));

        var background = snapshot.Servers.Single(server => server.IsHost);
        var relayed = snapshot.Servers.Single(server => server.IsRelay);

        await Assert.That(background.Marker).IsEqualTo(BackgroundPageSessions.BackgroundMarker);
        await Assert.That(background.Description.ProcessId).IsEqualTo(Environment.ProcessId);
        await Assert.That(background.Sessions.Count(session => SamePath(session.Directory, directory))).IsEqualTo(1);

        await Assert.That(relayed.Marker).IsEqualTo(BackgroundPageSessions.RelayMarkerPrefix + rig.OnlyRelay().Id);
        await Assert.That(relayed.Description.ProcessId).IsEqualTo(Environment.ProcessId).Because("a relay is named by the pid Windows read off its pipe");
        await Assert.That(relayed.Description.Client?.Name).IsEqualTo(BackgroundPipeClient.ClientName);
        await Assert.That(relayed.Description.WorkingDirectory).IsEqualTo(BackgroundPipeClient.Folder);
        await Assert.That(relayed.Sessions.Count(session => SamePath(session.Directory, directory))).IsEqualTo(1).Because("the session its client drives is not drawn under the relay");

        // The update core is told that no browser is up in it yet, since 2026-12-28.
        await Assert.That(new BackgroundSessions(rig.Host).Countdowns().Single().BrowserIsOpen).IsFalse();

        // Corrected 2026-10-10 (previously a close asked of the page was refused with
        // "ends with the client itself"): the maintainer's 17 a took the page's close
        // away, so the page has nothing to ask, and a relay ends with its client.
        await Assert.That(rig.Roster.Count).IsEqualTo(1);
    }

    /// <summary>
    /// The page's look at the sessions once a second waits for no listing of a folder: it answers
    /// at once with the traces listed last, and a trace written since is there a look later.
    /// </summary>
    /// <remarks>
    /// <b>Red with <c>PeekAsync</c> awaiting its listing</b>, <c>await ListTracesAsync(held)</c>
    /// before the compose: the listing is the file-system thread's, where a walk over every session
    /// folder or the deletion of a large one can be ahead of it, so the answer is not there as the
    /// call returns.
    /// </remarks>
    /// <returns>The assertion task.</returns>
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

        static int tracesIn(SessionsSnapshot snapshot) => snapshot.Servers.Single(server => server.IsHost).Sessions.Single().Traces.Count;

        await Assert.That(tracesIn(await page.ReadAsync(hang.Token))).IsEqualTo(1);

        // Twenty looks, because the thread, idle here, could end one listing in time.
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
    /// A Claude Code relay's conversation is named from its client's own records when the
    /// roster is drawn and at no other time, again at every draw, with the window its
    /// greeting named; and the log says where each was found and never what.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The maintainer's answer of 2026-10-10, verbatim: <i>"1.1-2.3 I accept all your
    /// recommendations"</i></b>: 1.1 c, the client's file for its process accepted by its
    /// <c>procStart</c>; 1.2 a, the extension's title rule; 1.3 c, read when drawn and
    /// never held; 1.5 a, the window. And from the brief: no log record carries a title,
    /// a prompt or a session id, only which source answered.
    /// </para>
    /// <para>
    /// <b>The records are the suite's, in scratch</b>, at the pid the rig's greeting names
    /// for its client.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-10</b> against a roster that named its relays in
    /// <see cref="RelayRoster.Connected"/>, which the update core decides by, against one
    /// that kept the first name it read, and against a log record that named the title.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
        var entry = page.Servers.Single(server => server.IsRelay);

        await Assert.That(entry.Conversation).IsEqualTo(new ConversationName("Apples, renamed", IsTitle: true));
        await Assert.That(entry.Window?.Key).IsEqualTo(Window);

        // The log says where each was found, each time that moved, and never what.
        var found = rig.Logs.Records.Where(log => log.Category.EndsWith(nameof(RelayRoster), StringComparison.Ordinal)).Select(log => log.Message).ToList();

        // In words since 2026-10-10, round 2 of the texts review, #191 (previously "found
        // by ProcessFile and named by AiTitle", the enums' member names).
        await Assert.That(string.Join(" | ", found)).IsEqualTo(
            $"Relay {drawn.Id}'s conversation was found in the file Claude Code keeps for its process, and its name is the title the model gave it. "
            + $"| Relay {drawn.Id}'s conversation was found in the file Claude Code keeps for its process, and its name is the title the person gave it.");

        foreach (var secret in new[] { Session, "Apple scales", "Apples, renamed", "weigh the apples" })
        {
            await Assert.That(rig.Logs.Records.Any(log => (log.Message + log.Exception).Contains(secret, StringComparison.Ordinal)))
                .IsFalse().Because($"a log record carries '{secret}'");
        }
    }

    /// <summary>
    /// The background's own lines say in words how it was started and what a relay could
    /// not be told, never an argument's raw value or a method's name on the wire.
    /// </summary>
    /// <remarks>
    /// <b>Added 2026-10-10, the texts polish, pages #187, #188 and #202.</b> Until that
    /// day every sign-in read <i>started by $(Arg0)</i>, because the Task Scheduler leaves
    /// the trigger's placeholder unexpanded, the installer's start read <i>started by
    /// first-run</i>, and a relay that missed a call-off <i>could not be told
    /// 'browserai/called-off'</i>. Planted red against the words as they were.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheBackgroundsLinesSayHowItWasStartedAndWhatARelayWasNotToldInWords()
    {
        // The placeholder the sign-in trigger leaves is the task's own.
        await Assert.That(BrowserAI.Registration.SignInTask.Arguments).EndsWith(" $(Arg0)");

        await Assert.That(Program.HowStarted("$(Arg0)")).IsEqualTo("at sign-in");
        await Assert.That(Program.HowStarted(BrowserAI.App.PersonStart.StartedByPerson)).IsEqualTo("by a person's start");
        await Assert.That(Program.HowStarted(BrowserAI.App.PersonStart.StartedByTheInstaller)).IsEqualTo("by the installer after an install");
        await Assert.That(Program.HowStarted(BrowserAI.App.PersonStart.StartedAfterAnUpdate)).IsEqualTo("by Velopack after an update");
        await Assert.That(Program.HowStarted(null)).IsEqualTo($"with no {Program.StartedByArgument}");
        await Assert.That(Program.HowStarted("a scheduler of its own")).IsEqualTo($"with {Program.StartedByArgument} 'a scheduler of its own'");

        await Assert.That(RelayRoster.Told(RelayProtocol.CalledOff)).IsEqualTo("that the update was called off");
        await Assert.That(RelayRoster.Told(RelayProtocol.End)).IsEqualTo("to end for the update");
    }

    /// <summary>
    /// A Codex relay is <i>Codex in &lt;folder&gt;</i> until a call names its thread, and
    /// then the name Codex's index gives the thread of the first call that named one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>1.4 a, decided 2026-10-10</b>: every Codex call's <c>_meta</c> carries
    /// <c>threadId</c>, 24 of 24 in the measurement, and nothing names the thread before
    /// the first call. The link reads it off the call on its way to the session host and
    /// passes the call on unchanged.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-10</b> against a link that took the thread of every call,
    /// so a later call naming another thread renamed the relay.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
        _ = await relay.ListAsync();

        var before = (await rig.Roster.ConnectedWithNamesAsync()).Single();

        await Assert.That(before.Label).IsEqualTo(new ConversationName("Codex in BackgroundTests", IsTitle: false));
        await Assert.That(before.Conversation).IsNull();

        // A call naming its thread, as every Codex call does; its answer, a refusal for
        // naming no session, says the link has read it.
        _ = await relay.RequestAsync("tools/call", CodexCall(Thread));

        var after = (await rig.Roster.ConnectedWithNamesAsync()).Single();

        await Assert.That(after.Conversation).IsEqualTo(Thread);
        await Assert.That(after.Label).IsEqualTo(new ConversationName("Lemon list", IsTitle: true));

        // A later call naming another thread changes nothing: one server, one thread.
        _ = await relay.RequestAsync("tools/call", CodexCall(Other));

        await Assert.That((await rig.Roster.ConnectedWithNamesAsync()).Single().Label?.Text).IsEqualTo("Lemon list");
    }

    /// <summary>
    /// A Codex relay whose thread Codex's index does not name is called by the thread's
    /// first message, and the log says only where the name was found.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>1.4 a as the maintainer approved it on 2026-10-10</b>: the index's name, else the
    /// first message, else <i>Codex in &lt;folder&gt;</i>. And from the brief: no log
    /// record carries a title, a prompt or an id, and a first message is a prompt.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-10</b> against a log record that carried the name.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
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
        _ = await relay.ListAsync();
        _ = await relay.RequestAsync("tools/call", CodexCall(Thread));

        var drawn = (await rig.Roster.ConnectedWithNamesAsync()).Single();

        await Assert.That(drawn.Label).IsEqualTo(new ConversationName(FirstMessage, IsTitle: true));

        var found = rig.Logs.Records.Where(log => log.Category.EndsWith(nameof(RelayRoster), StringComparison.Ordinal)).Select(log => log.Message).ToList();

        await Assert.That(found).Contains($"Relay {drawn.Id}'s conversation was found in the thread id of Codex's first call that carried one, and its name is the thread's first message, from its rollout.");

        foreach (var secret in new[] { Thread, FirstMessage })
        {
            await Assert.That(rig.Logs.Records.Any(log => (log.Message + log.Exception).Contains(secret, StringComparison.Ordinal)))
                .IsFalse().Because($"a log record carries '{secret}'");
        }
    }

    /// <summary>A relay's greeting from the rig, for another client and with the conversation's facts and a window.</summary>
    /// <param name="rig">The background.</param>
    /// <param name="clientName">What the client calls itself.</param>
    /// <param name="facts">Where the client keeps its conversation.</param>
    /// <param name="window">The VS Code window, or <see langword="null"/>.</param>
    /// <returns>The frame.</returns>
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
    /// <param name="thread">The thread.</param>
    /// <returns>The parameters.</returns>
    private static JsonObject CodexCall(string thread) => new()
    {
        ["_meta"] = new JsonObject { ["threadId"] = thread, ["sessionId"] = thread, ["callId"] = "call_suite_1", ["progressToken"] = 1 },
        ["name"] = "browser_navigate",
        ["arguments"] = new JsonObject { ["url"] = "data:text/html,<h1>ok</h1>" },
    };

    /// <summary>Opens a connection, sends one request first, and reads its one answer.</summary>
    /// <param name="rig">The background.</param>
    /// <param name="method">The request's method.</param>
    /// <param name="parameters">Its parameters.</param>
    /// <returns>The answer.</returns>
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
    /// <param name="rig">The background.</param>
    /// <param name="hello">The greeting.</param>
    /// <returns>The refusal.</returns>
    private static async Task<WireFrame> RefusedAsync(BackgroundServerRig rig, string hello)
    {
        using var relay = await rig.ConnectAsync();

        await relay.SendAsync(hello);

        var answer = await relay.NextAsync();

        await Assert.That(answer.Error).IsNotNull().Because(answer.Text);
        await Assert.That(answer.IdText).IsEqualTo(RelayWire.IdPrefix + "hello");
        await Assert.That(await relay.ClosedAsync()).IsTrue().Because("a refused relay's connection was left open");
        await Assert.That(rig.Roster.Count).IsEqualTo(0).Because("a refused relay was admitted to the roster");

        return answer;
    }

    /// <summary>The sessions of an update core whose close ends when the arm says so.</summary>
    private sealed class SessionsTheArmCloses : IUpdateSessions
    {
        private readonly TaskCompletionSource _closing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Completes once the update has asked for the close.</summary>
        public Task Closing => _closing.Task;

        /// <inheritdoc />
        public IReadOnlyList<ListedSession> Countdowns() => [];

        /// <inheritdoc />
        public Task CloseAllAsync(CancellationToken cancellationToken)
        {
            _ = _closing.TrySetResult();
            return _closed.Task.WaitAsync(cancellationToken);
        }

        /// <summary>Lets the close end.</summary>
        public void Close() => _ = _closed.TrySetResult();
    }

    /// <summary>A server on the rig's own name and host, or the reason it could not take the name.</summary>
    /// <param name="rig">The rig whose name, host and roster it takes.</param>
    /// <param name="verbs">Its verbs.</param>
    /// <param name="refusal">Why the name could not be taken.</param>
    /// <returns>The server, not yet accepting, or <see langword="null"/>.</returns>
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

    /// <summary>
    /// A relay's connection that fails every notice it is asked to send, with the
    /// exception an arm gives it, and has gone already.
    /// </summary>
    /// <param name="failure">What every notice throws.</param>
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

    /// <summary>The kind a refusal names in <c>data.refusal</c>.</summary>
    /// <param name="answer">The refusal.</param>
    /// <returns>Its kind.</returns>
    private static string? Kind(WireFrame answer) => Json.Text(answer.Error?["data"], "refusal");

    /// <summary>The sentence a refusal carries.</summary>
    /// <param name="answer">The refusal.</param>
    /// <returns>Its message.</returns>
    private static string? Sentence(WireFrame answer) => Json.Text(answer.Error, "message");

    /// <summary>A relay's notification of its own, carrying a countdown.</summary>
    /// <param name="method">The method.</param>
    /// <param name="idleAt">The countdown.</param>
    /// <returns>The frame.</returns>
    private static string Notification(string method, DateTimeOffset idleAt) => new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["method"] = method,
        ["params"] = new JsonObject { ["idleAt"] = RelayWire.Instant(idleAt) },
    }.ToJsonString();

    /// <summary>Whether two spellings name one directory.</summary>
    /// <param name="first">One.</param>
    /// <param name="second">The other.</param>
    /// <returns>Whether their full paths agree, case aside.</returns>
    private static bool SamePath(string first, string second) =>
        string.Equals(Path.GetFullPath(first).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(second).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

    /// <summary>The arguments of a <c>browserai_init</c> call opening one session.</summary>
    /// <remarks>
    /// <b>All four of the session's settings are named</b>, at today's defaults: since
    /// F2 d an init that leaves one out is refused.
    /// </remarks>
    /// <param name="directory">The session directory.</param>
    /// <returns>The call's parameters.</returns>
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

    /// <summary>A client's call naming a session, with a <c>url</c> only for the tool that takes one.</summary>
    /// <remarks>
    /// ⚠️ <b>Corrected 2026-10-10 (previously every call carried a <c>url</c>)</b>: a
    /// <c>browser_snapshot</c> with one is refused for an argument its schema does not
    /// have before it reaches the child, so the arm that holds a snapshot in the child
    /// raced that refusal against its own in-flight check, and lost it on one run of
    /// that day.
    /// </remarks>
    /// <param name="id">The request id.</param>
    /// <param name="directory">The session.</param>
    /// <param name="tool">The tool.</param>
    /// <returns>The frame.</returns>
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
