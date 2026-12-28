// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Text.Json.Nodes;
using BrowserAI.Coordination;
using BrowserAI.Hosting;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The session host: one set of sessions served to several connections, a session
/// that outlives the connection that opened it, and the rules that let one go.
/// </summary>
/// <remarks>
/// <para>
/// <b>Q366 b, the maintainer's words of 2026-10-03, verbatim:</b> <i>"Q366 b - lets go
/// with a fully build option c. If the server crashes and the coordinator loses the
/// pipe, keep the browser around with the already running activity timeout timer
/// active. This allows restarting vscode, the claude code plugin or soemthing without
/// losing the state. And the timer logic for cleaning up inactive sessions already
/// exsits. Of course if a close or destroy is called explicitly then do clean it
/// up."</i> And from P7: <i>"it all needs to be done in a super safe way so we don't
/// permanently leak stuff."</i>
/// </para>
/// <para>
/// <b>Every arm runs in process</b>, over <see cref="SessionHostRig"/>: a connection
/// ends the way a front that dies ends it, and the session doubles say whether a
/// browser is up. The real processes are the host-mode arms' business.
/// </para>
/// </remarks>
internal sealed class SessionHostTests
{
    /// <summary>An idle period the manual clock is advanced past; it never passes by itself.</summary>
    private static readonly TimeSpan ShortPeriod = TimeSpan.FromSeconds(30);

    /// <summary>What a resume says to a connection that did not create the session it opens.</summary>
    private const string NotCreatedHere = "NOTE: you are driving a session this connection did not create";

    /// <summary>
    /// A session outlives the connection that opened it, and the next connection that
    /// names it drives the same child, with its browser as it was.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ASessionOutlivesTheConnectionThatOpenedItAndTheNextConnectionDrivesItsBrowserAsItWas()
    {
        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var first = await rig.ConnectAsync("the client before its restart");
        var directory = await OpenAsync(first, sessions, "kept-across-a-restart");

        await NavigateAsync(first, directory);

        var child = sessions.SessionChildren.Single();

        await Assert.That(child.BrowserIsOpen).IsTrue();

        await first.EndAsync();

        await Assert.That(rig.Host.Sessions.Find(directory)).IsNotNull()
            .Because("a session whose client went with its browser up is kept, not torn down");
        await Assert.That(child.HasStopped).IsFalse();

        var second = await rig.ConnectAsync("the same client after its restart");

        var snapshot = await second.CallAsync("browser_snapshot", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite's client after a restart, picking its session up again",
        });

        await Assert.That((bool?)snapshot["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(snapshot));
        await Assert.That(child.ToolCallsReceived).Contains("browser_snapshot");
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(1)
            .Because("the call went to the child the session already had, and none was started");
        await Assert.That(rig.Host.Sessions.Find(directory)!.AttachedTo).IsEqualTo(second.Proxy.Connection);
    }

    /// <summary>
    /// A client that re-dials the session host and calls before it lists is refused
    /// once, and its next call reaches the session it kept.
    /// </summary>
    /// <remarks>
    /// <b>Found by the research of 2026-10-03 into the client at startup.</b> A Claude
    /// Code that re-dials lists nothing, measured for Q261. ⚠️ <i>Corrected 2026-10-10
    /// (previously <c>AClientThatRedialsTheHostWithoutListingIsRefusedOnceInWordsTrueOfTheHost</c>,
    /// which held a sentence of the session host's own, "It reached BrowserAI's session
    /// host, version ...")</i>: since the one-binary build every connection to the
    /// background is a relay's, and the relay lists for it, so no product path reached
    /// that sentence and the texts review had it deleted. A host connection with no relay
    /// in front of it, which only this rig makes, meets the one sentence there is.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AClientThatRedialsTheHostWithoutListingIsRefusedOnceAndItsNextCallGoesThrough()
    {
        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        const string ClientName = "claude-code";

        var first = await rig.ConnectAsync(ClientName);
        var directory = await OpenAsync(first, sessions, "redialled-without-a-list");

        await NavigateAsync(first, directory);
        await first.EndAsync();

        var redialled = await rig.ConnectAsync(ClientName, listTools: false);

        var refused = await redialled.CallAsync("browser_snapshot", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite's client after a re-dial, calling before it lists",
        });

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(HostConnection.TextOf(refused)).StartsWith(
            SessionErrors.ToolListPredatesThisServer("browser_snapshot", BuildVersion.Current, ClientName));
        await Assert.That(HostConnection.TextOf(refused)).Contains("\n\nThe tools this BrowserAI has now:\n- " + SessionToolSurface.Init + ": ");
        await Assert.That(HostConnection.TextOf(refused)).DoesNotContain("session host");
        await Assert.That(sessions.SessionChildren.Single().ToolCallsReceived).DoesNotContain("browser_snapshot");

        var served = await redialled.CallAsync("browser_snapshot", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite's client calling again, which is forwarded",
        });

        await Assert.That((bool?)served["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(served));
        await Assert.That(sessions.SessionChildren.Single().ToolCallsReceived).Contains("browser_snapshot");
    }

    /// <summary>
    /// A session another open connection drives is refused, naming that client, and
    /// nothing reaches its child.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ASessionAnotherOpenConnectionDrivesIsRefusedAndNothingReachesItsChild()
    {
        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var driving = await rig.ConnectAsync("the client that opened it");
        var directory = await OpenAsync(driving, sessions, "driven-elsewhere");

        await NavigateAsync(driving, directory);

        var other = await rig.ConnectAsync("another client");

        var refused = await other.CallAsync("browser_snapshot", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite naming a session another client drives",
        });

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(HostConnection.TextOf(refused)).IsEqualTo(
            SessionErrors.SessionDrivenByAnotherClient("browser_snapshot", directory, driving.Proxy.Connection.Conversation()));
        await Assert.That(sessions.SessionChildren.Single().ToolCallsReceived).DoesNotContain("browser_snapshot");

        // And the session goes on serving the client that drives it.
        var served = await driving.CallAsync("browser_snapshot", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite's driving client, still served",
        });

        await Assert.That((bool?)served["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(served));
    }

    /// <summary>
    /// A session whose client went with no browser up is let go at once: its child
    /// ends and its directory is free.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ASessionWhoseClientWentWithNoBrowserUpIsLetGoAtOnce()
    {
        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var client = await rig.ConnectAsync();
        var directory = await OpenAsync(client, sessions, "nothing-to-keep");
        var child = sessions.SessionChildren.Single();

        await Assert.That(child.BrowserIsOpen).IsFalse();

        await client.EndAsync();

        await AssertLetGoAsync(rig, directory, child);
    }

    /// <summary>
    /// A session whose browser the caller closed is let go when its client goes:
    /// the close was the caller's own, and nothing is left to keep.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ASessionTheCallerClosedIsLetGoWhenItsClientGoes()
    {
        await using var sessions = await NewSessionsAsync();

        await using var rig = await SessionHostRig.StartAsync(sessions);

        var client = await rig.ConnectAsync();
        var directory = await OpenAsync(client, sessions, "closed-then-left");

        await NavigateAsync(client, directory);

        // browserai_close since 2026-10-08, F1 a (previously browser_close).
        var closed = await client.CallAsync(SessionToolSurface.Close, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite closing its own browser before it goes",
        });

        await Assert.That((bool?)closed["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(closed));

        // ⚠️ Added 2026-12-28: what a refused reinstall tells its caller of this session. The
        // close alone leaves the browsers claimed, and the end of the conversation frees them.
        var browsers = sessions.Environment.Paths.BrowsersDirectory;

        using (var stillClaimed = (await MaintenanceLock.TryTakeExclusiveAsync(browsers, ProvisionedBrowsers.Chromium)).Lock)
        {
            await Assert.That(stillClaimed).IsNull();
        }

        await client.EndAsync();

        await AssertLetGoAsync(rig, directory, sessions.SessionChildren.Single());

        using var free = (await MaintenanceLock.TryTakeExclusiveAsync(browsers, ProvisionedBrowsers.Chromium)).Lock;

        await Assert.That(free).IsNotNull();
    }

    /// <summary>
    /// A headless session whose client went is kept while its idle timer runs, and is
    /// let go by the idle close and not a tick before.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AHeadlessSessionWhoseClientWentIsLetGoByItsIdleCloseAndNotBefore()
    {
        var clock = new ManualClock();

        await using var sessions = await NewSessionsAsync(browserIdlePeriod: ShortPeriod, clock: clock);
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var client = await rig.ConnectAsync();
        var directory = await OpenAsync(client, sessions, "kept-until-idle");

        await NavigateAsync(client, directory);

        var child = sessions.SessionChildren.Single();

        await client.EndAsync();

        // One tick short of the period since the last call: kept.
        clock.AdvanceTicks(ShortPeriod.Ticks - ManualClock.OneTick);

        await Assert.That(rig.Host.Sessions.Find(directory)).IsNotNull();
        await Assert.That(child.HasStopped).IsFalse();

        // Past it: the idle close ends the child and the host lets the session go.
        // Advanced in a loop, because the call's in-flight scope is released after
        // its answer is on the wire, and an advance that lands before that re-arms
        // the timer for a whole period, correctly.
        await WaitUntilAsync(
            () =>
            {
                clock.Advance(ShortPeriod);
                return rig.Host.Sessions.Find(directory) is null;
            },
            "the idle close of a session whose client went never let it go");

        await AssertLetGoAsync(rig, directory, child);
    }

    /// <summary>
    /// The host says when each session it holds was last used: the last call that named it,
    /// and no call that named another.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheHostSaysWhenEachSessionWasLastUsed()
    {
        var clock = new ManualClock();

        await using var sessions = await NewSessionsAsync(browserIdlePeriod: ShortPeriod, clock: clock);
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var client = await rig.ConnectAsync("claude-code");
        var used = await OpenAsync(client, sessions, "used-twice");
        var left = await OpenAsync(client, sessions, "used-once");

        await NavigateAsync(client, used);
        await NavigateAsync(client, left);

        var once = clock.GetUtcNow();

        // Each call is noted before its answer goes out, so nothing here waits.
        await Assert.That(Held(rig, used).LastUsedAt).IsEqualTo(once);
        await Assert.That(Held(rig, left).LastUsedAt).IsEqualTo(once);

        clock.AdvanceTicks(ShortPeriod.Ticks / 2);
        await NavigateAsync(client, used);

        await Assert.That(Held(rig, used).LastUsedAt).IsEqualTo(clock.GetUtcNow());
        await Assert.That(Held(rig, left).LastUsedAt).IsEqualTo(once);
    }

    /// <summary>
    /// The host says, of every session it holds, which client drives it and through
    /// which server, and of a session whose client has gone that it is kept, with the
    /// time its idle close ends it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>What the sessions page reads to show a kept session for what it is</b>, asked
    /// for on 2026-10-03 when option c arrived. The time is the idle
    /// timer's own deadline, read under its lock on the rig's clock.
    /// </para>
    /// <para>
    /// ⚠️ <b>A headed one has a time too since 2026-10-08</b>, E2 (previously "or none
    /// for a headed one"): a visible window closes after its own hour, six of this
    /// rig's periods.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task TheHostSaysWhoDrivesEachSessionAndThatOneWhoseClientWentIsKeptAndUntilWhen()
    {
        var clock = new ManualClock();

        await using var sessions = await NewSessionsAsync(browserIdlePeriod: ShortPeriod, clock: clock);
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var client = await rig.ConnectAsync("claude-code");
        var headless = await OpenAsync(client, sessions, "described-headless");
        var headed = await OpenAsync(client, sessions, "described-headed", headed: true);

        await NavigateAsync(client, headless);
        await NavigateAsync(client, headed);

        // Driven: both name the client and the server it relays through. The idle
        // close is read once the call's own scope has been released.
        var idleCloseAt = clock.GetUtcNow() + ShortPeriod;

        // ⚠️ And the headed one's, six periods after its last call since 2026-10-08:
        // a visible window's hour at this rig's scale.
        var headedCloseAt = clock.GetUtcNow() + (ShortPeriod * (SessionTimes.VisibleIdleMinutes / SessionTimes.HiddenIdleMinutes));

        await WaitUntilAsync(
            () => Held(rig, headless).IdleCloseAt == idleCloseAt && Held(rig, headed).IdleCloseAt == headedCloseAt,
            "the sessions never said their idle closes lie their own periods after their last calls");

        var drivenHeadless = Held(rig, headless);
        var drivenHeaded = Held(rig, headed);

        await Assert.That(drivenHeadless.Kept).IsFalse();
        await Assert.That(drivenHeadless.Headed).IsFalse();
        await Assert.That(drivenHeadless.DrivenBy).IsEqualTo("claude-code");
        await Assert.That(drivenHeadless.DrivenThrough).IsNotNull();
        await Assert.That(drivenHeaded.Kept).IsFalse();
        await Assert.That(drivenHeaded.Headed).IsTrue();
        await Assert.That(drivenHeaded.DrivenBy).IsEqualTo("claude-code");
        await Assert.That(drivenHeaded.DrivenThrough).IsEqualTo(drivenHeadless.DrivenThrough);
        await Assert.That(drivenHeaded.IdleCloseAt).IsEqualTo(headedCloseAt);

        // The client goes: both are kept, nobody drives them, and what ends each is said.
        await client.EndAsync();

        await WaitUntilAsync(
            () => Held(rig, headless).Kept && Held(rig, headed).Kept,
            "the sessions whose client went were never described as kept");

        var keptHeadless = Held(rig, headless);
        var keptHeaded = Held(rig, headed);

        await Assert.That(keptHeadless.BrowserOpen).IsTrue();
        await Assert.That(keptHeadless.DrivenBy).IsNull();
        await Assert.That(keptHeadless.DrivenThrough).IsNull();
        await Assert.That(keptHeadless.IdleCloseAt).IsEqualTo(idleCloseAt);
        await Assert.That(keptHeaded.BrowserOpen).IsTrue();
        await Assert.That(keptHeaded.DrivenBy).IsNull();
        await Assert.That(keptHeaded.IdleCloseAt).IsEqualTo(headedCloseAt);
    }

    /// <summary>
    /// A headed session whose client went is kept for as long as its window is open,
    /// and let go at the first look after the person has closed it.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AHeadedSessionWhoseClientWentIsKeptUntilItsWindowClosesThenLetGo()
    {
        var clock = new ManualClock();

        await using var sessions = await NewSessionsAsync(clock: clock);
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var client = await rig.ConnectAsync();
        var directory = await OpenAsync(client, sessions, "kept-while-its-window-is-open", headed: true);

        await NavigateAsync(client, directory);

        var child = sessions.SessionChildren.Single();

        await client.EndAsync();

        // Many looks with the window open: kept, and no timer closes it (Q326 a).
        for (var look = 0; look < 10; look++)
        {
            clock.Advance(LiveSession.DetachedWindowLook);
        }

        await Assert.That(rig.Host.Sessions.Find(directory)).IsNotNull()
            .Because("a headed session is not closed for idleness, and its window is still open");
        await Assert.That(child.HasStopped).IsFalse();

        child.CloseTheWindow();

        await WaitUntilAsync(
            () =>
            {
                clock.Advance(LiveSession.DetachedWindowLook);
                return rig.Host.Sessions.Find(directory) is null;
            },
            "a headed session whose window was closed was never let go");

        await AssertLetGoAsync(rig, directory, child);
    }

    /// <summary>
    /// A resume from the next connection takes a kept session over and says that its
    /// browser was kept and nothing needed restoring.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AResumeFromTheNextConnectionTakesOverAKeptSessionAndSaysItsBrowserWasKept()
    {
        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var first = await rig.ConnectAsync();
        var directory = await OpenAsync(first, sessions, "resumed-after-a-restart");

        await NavigateAsync(first, directory);
        await first.EndAsync();

        var second = await rig.ConnectAsync();

        var resumed = await second.CallAsync("browserai_resume", new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite's client after a restart, resuming what it had",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var text = HostConnection.TextOf(resumed);

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(text);
        await Assert.That(text).Contains(SessionManager.KeptWhileItsClientWasAway);

        // ⚠️ Since 2026-10-04 the no-op leads with the maintainer's words, "the
        // session is already live" (previously SessionManager.BrowserIsUpSoNothingWasApplied).
        await Assert.That(text).StartsWith(SessionManager.AlreadyLive(browserUp: true, purposeChanged: false));
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(1).Because("the resume started no child");
        await Assert.That(rig.Host.Sessions.Find(directory)!.AttachedTo).IsEqualTo(second.Proxy.Connection);
    }

    /// <summary>
    /// A resume that follows one refused because the session's Firefox profile was held
    /// open does not tell the connection that created the session that it did not, and a
    /// connection that did not create it is told.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The hazard row of the maintainer's 163, 2026-10-13</b>, seen once in the rig of
    /// 125 b: a resume refused for a profile a short-lived Firefox held, and five seconds
    /// later a resume that opened the session and told the connection that had made it
    /// with <c>browserai_init</c> that it was driving a session this connection did not
    /// create. The resume tears the closed session down before it opens it again, and the
    /// session it tore down was the one thing that held who had made it.
    /// </para>
    /// <para>
    /// <b>The profile is held the way Firefox holds it</b>, by a probe in another process
    /// with <c>parent.lock</c> open for reading and writing and shared with nobody, so the
    /// refusal is the launch's own preflight and nothing here turns on timing.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AResumeAfterOneRefusedForAHeldProfileStillKnowsWhichConnectionCreatedTheSession()
    {
        var tabs = new FakeFirefoxTabs([("Reopened page", "http://127.0.0.1:54321/reopened?tab=1")]);

        await using var sessions = await NewSessionsAsync(child =>
        {
            child.Tools[FirefoxRestore.TabsTool] = tabs.Behaviour();
            child.Tools[FirefoxRestore.RunCodeTool] = tabs.DocumentRead();
        });

        // Seeded complete, so the session's browser counts as installed and a resume starts
        // it, as a resume of a Firefox session does on a machine that has one.
        await InstallationMarker.WriteAsync(Path.Combine(sessions.Environment.Paths.BrowsersDirectory, $"firefox-{BrowserAiPaths.FirefoxRevision}"));

        await using var rig = await SessionHostRig.StartAsync(sessions);

        var creator = await rig.ConnectAsync("the client that creates the session");
        var directory = Path.Combine(sessions.Root, "refused-for-a-held-profile");
        var profile = Path.Combine(directory, SessionLayout.ProfileFolderName);

        var opened = await creator.CallAsync(SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the Firefox session whose resume is refused while its profile is held",
            ["browser"] = ProvisionedBrowsers.Firefox,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(opened));

        // Closed, so the resume below tears the session down and opens it again.
        await CloseAsync(creator, directory, "the suite closing the session so a resume opens it again");

        using var scratch = await ScratchDirectory.CreateAsync("host-held-profile");
        using var scope = new JobObjectScope();

        var ready = Path.Combine(scratch.Path, "holder.json");
        var holder = await scope.LaunchAsync(
            await PlantedProbe.ExecutablePathAsync(),
            scratch.Path,
            "hold-file",
            FirefoxProfile.LockFileIn(profile),
            ready);

        var holderCreated = ProcessIdentity.CreationTimeOf(holder.Id);
        _ = await ProbeReport.ReadAsync(ready, TestDefaults.ProcessHang);

        var refused = await creator.CallAsync(SessionToolSurface.Resume, ResumeArguments(directory, "the suite resuming while something holds the profile"));

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(HostConnection.TextOf(refused)).Contains("is held open by another process");

        ProcessIdentity.Terminate(holder.Id, holderCreated);

        await Assert.That(await ProcessIdentity.WaitUntilGoneAsync(holder.Id, holderCreated, TestDefaults.ProcessHang)).IsTrue();
        await Assert.That(FirefoxProfile.Inspect(profile).MayLaunch).IsTrue();

        var resumed = await creator.CallAsync(SessionToolSurface.Resume, ResumeArguments(directory, "the suite resuming once the profile is free"));
        var text = HostConnection.TextOf(resumed);

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(text);
        await Assert.That(text).DoesNotContain(NotCreatedHere);

        // The control: a connection that did not create the session is told, so what holds
        // above is about who made it and not a note that is never written.
        await CloseAsync(creator, directory, "the suite closing the session before its client goes");
        await creator.EndAsync();
        await AssertLetGoAsync(rig, directory, sessions.SessionChildren[^1]);

        var other = await rig.ConnectAsync("a client that did not create the session");
        var theirs = await other.CallAsync(SessionToolSurface.Resume, ResumeArguments(directory, "the suite resuming a session another client made"));
        var told = HostConnection.TextOf(theirs);

        await Assert.That((bool?)theirs["isError"]).IsNotEqualTo(true).Because(told);
        await Assert.That(told).Contains(NotCreatedHere);
    }

    /// <summary>
    /// A resume of a KEPT session that asks for a setting its last run did not have is
    /// held back once, and one that asks for what it runs with is answered "the session
    /// is already live".
    /// </summary>
    /// <remarks>
    /// <b>The rule covers a kept session too</b>, because a resume of one goes through
    /// the same branch once the claim has taken it over. ⚠️ <i>Rewritten 2026-10-08 for
    /// F2 d (previously <c>AResumeOfAKeptSessionIsRefusedOnAConflictingSettingAndAlreadyLiveWithout</c>,
    /// which asserted Q324 a's refusal, deleted the same day)</i>: the held-back call
    /// started no child, and its countdown started again.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AResumeOfAKeptSessionIsHeldBackOnAChangedSettingAndAlreadyLiveWithout()
    {
        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var first = await rig.ConnectAsync();
        var directory = await OpenAsync(first, sessions, "kept-and-resumed-with-settings");

        await NavigateAsync(first, directory);
        await first.EndAsync();

        var second = await rig.ConnectAsync();

        var held = await second.CallAsync("browserai_resume", new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite asking a kept session for a window",
            ["headed"] = true,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var heldText = HostConnection.TextOf(held);
        var lastRun = new SessionRunSettings(false, false, false, BrowserAI.Runtime.RunOptions.Default, IdleSetting.Of(10));

        await Assert.That((bool?)held["isError"]).IsTrue().Because(heldText);
        await Assert.That(heldText).IsEqualTo(SessionErrors.SettingsHeldBack(
            [new SettingDifference(RunSettingNames.Headed, "false", "true", LeftOut: false)],
            lastRun,
            lastRun with { Headed = true },
            ResumeFinds.LiveWithItsBrowserUp));
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(1).Because("a held-back resume starts no child");

        var same = await second.CallAsync("browserai_resume", new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite resuming the kept session as it runs",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var text = HostConnection.TextOf(same);

        await Assert.That((bool?)same["isError"]).IsNotEqualTo(true).Because(text);
        await Assert.That(text).StartsWith("The session is already live");
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(1).Because("the resume started no child");
    }

    /// <summary>
    /// A destroy from a connection that does not drive the session is refused while
    /// the client that does is still connected, and the session goes on.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ADestroyFromAnotherOpenConnectionIsRefusedAndTheSessionGoesOn()
    {
        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var driving = await rig.ConnectAsync("the client that opened it");
        var directory = await OpenAsync(driving, sessions, "not-yours-to-destroy");
        var other = await rig.ConnectAsync("another client");

        var refused = await other.CallAsync("browserai_destroy", new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite destroying a session another client drives",
        });

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(HostConnection.TextOf(refused)).IsEqualTo(
            SessionErrors.SessionDrivenByAnotherClient("browserai_destroy", directory, driving.Proxy.Connection.Conversation()));
        await Assert.That(Directory.Exists(directory)).IsTrue();
        await Assert.That(rig.Host.Sessions.Find(directory)).IsNotNull();
    }

    /// <summary>
    /// A child's progress reaches the connection that drives its session now, after a
    /// takeover, and not the connection that opened it.
    /// </summary>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task AChildsProgressReachesTheConnectionThatDrivesItsSessionNow()
    {
        await using var sessions = await NewSessionsAsync(
            child => child.Tools["browser_snapshot"] = new FakeToolBehaviour { ProgressUpdates = 2 });

        await using var rig = await SessionHostRig.StartAsync(sessions);

        var first = await rig.ConnectAsync();
        var directory = await OpenAsync(first, sessions, "progress-after-a-takeover");

        await NavigateAsync(first, directory);
        await first.EndAsync();

        var second = await rig.ConnectAsync();

        var answered = await second.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_snapshot",
            ["arguments"] = new JsonObject
            {
                ["session"] = directory,
                ["why"] = "the suite asking for progress on a session it took over",
            },
            ["_meta"] = new JsonObject { ["progressToken"] = "takeover-progress" },
        });

        await Assert.That((bool?)answered["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(answered));

        // The relay is asynchronous, so a notification may land after the result
        // of the call that provoked it, and a client sees only what it reads.
        int progress() => second.Client.FramesReceived
            .Select(System.Text.Encoding.UTF8.GetString)
            .Count(frame => frame.Contains("notifications/progress", StringComparison.Ordinal)
                && frame.Contains("takeover-progress", StringComparison.Ordinal));

        await second.Client.ReadUntilAsync(() => progress() >= 2);

        await Assert.That(progress()).IsEqualTo(2);
    }

    /// <summary>
    /// A rig's sessions whose children answer every tool these arms call, and nothing
    /// opened up front.
    /// </summary>
    /// <remarks>
    /// <b>The fake child answers only tools an arm programmed</b>, and an unanswered
    /// <c>browser_close</c> is an error the shutdown logs and goes past, so the close
    /// is programmed too: the arms are about which sessions are kept, and a close that
    /// fails would be a second thing for a reader of the log to account for.
    /// </remarks>
    /// <param name="also">Programs anything an arm needs beyond the three tools.</param>
    /// <param name="browserIdlePeriod">The idle period, when an arm drives it.</param>
    /// <param name="clock">The clock, when an arm drives it.</param>
    /// <returns>The environment, which the arm disposes.</returns>
    private static async Task<RigSessionEnvironment> NewSessionsAsync(
        Action<FakePlaywrightChild>? also = null,
        TimeSpan? browserIdlePeriod = null,
        ManualClock? clock = null) =>
        await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour();
                child.Tools["browser_snapshot"] = new FakeToolBehaviour();
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
                also?.Invoke(child);
            },
            opensDefaultSession: false,
            browserIdlePeriod: browserIdlePeriod,
            clock: clock);

    /// <summary>Opens a session from a connection and returns its directory.</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="sessions">The rig, whose scratch root the session goes under.</param>
    /// <param name="name">The directory's leaf name.</param>
    /// <param name="headed">Whether the session's browser has a window.</param>
    /// <returns>The session directory.</returns>
    private static async Task<string> OpenAsync(HostConnection connection, RigSessionEnvironment sessions, string name, bool headed = false)
    {
        var directory = Path.Combine(sessions.Root, name);

        var answer = await connection.CallAsync("browserai_init", new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session the session host's arms open",
            ["headed"] = headed,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = headed ? 60 : 10,
        });

        if ((bool?)answer["isError"] is true)
        {
            throw new InvalidOperationException($"The rig could not open '{directory}': {HostConnection.TextOf(answer)}");
        }

        return directory;
    }

    /// <summary>Closes a session's browser from the connection that drives it, and keeps the session.</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="directory">The session.</param>
    /// <param name="why">Why, for the session's record.</param>
    /// <returns>The close.</returns>
    private static async Task CloseAsync(HostConnection connection, string directory, string why)
    {
        var closed = await connection.CallAsync(SessionToolSurface.Close, new JsonObject
        {
            ["session"] = directory,
            ["why"] = why,
        });

        if ((bool?)closed["isError"] is true)
        {
            throw new InvalidOperationException($"The close of '{directory}' failed: {HostConnection.TextOf(closed)}");
        }
    }

    /// <summary>A resume that asks for the settings <see cref="OpenAsync"/> and the Firefox arm open with.</summary>
    /// <param name="directory">The session.</param>
    /// <param name="why">Why, for the session's record.</param>
    /// <returns>The arguments.</returns>
    private static JsonObject ResumeArguments(string directory, string why) => new()
    {
        ["directory"] = directory,
        ["why"] = why,
        ["headed"] = false,
        ["transcript"] = false,
        ["captureNetwork"] = false,
        ["idleMinutes"] = 10,
    };

    /// <summary>Navigates a session, which brings its double's browser up.</summary>
    /// <param name="connection">The connection that drives it.</param>
    /// <param name="directory">The session.</param>
    /// <returns>The navigation.</returns>
    private static async Task NavigateAsync(HostConnection connection, string directory)
    {
        var answer = await connection.CallAsync("browser_navigate", new JsonObject
        {
            ["url"] = "data:text/html,<h1>ok</h1>",
            ["session"] = directory,
            ["why"] = "the suite bringing the session's browser up",
        });

        if ((bool?)answer["isError"] is true)
        {
            throw new InvalidOperationException($"The navigation on '{directory}' failed: {HostConnection.TextOf(answer)}");
        }
    }

    /// <summary>What the host says of one session it holds.</summary>
    /// <param name="rig">The rig.</param>
    /// <param name="directory">The session.</param>
    /// <returns>The description.</returns>
    private static HeldSession Held(SessionHostRig rig, string directory) =>
        rig.Host.Sessions.Held().Single(session => string.Equals(
            Path.GetFullPath(session.Directory),
            Path.GetFullPath(directory),
            StringComparison.OrdinalIgnoreCase));

    /// <summary>Asserts that the host let a session go: not held, its child ended, its directory free.</summary>
    /// <param name="rig">The rig.</param>
    /// <param name="directory">The session.</param>
    /// <param name="child">The session's double.</param>
    /// <returns>The assertion task.</returns>
    private static async Task AssertLetGoAsync(SessionHostRig rig, string directory, FakePlaywrightChild child)
    {
        await WaitUntilAsync(
            () => rig.Host.Sessions.Find(directory) is null && child.HasStopped,
            "the session was not let go: the host still holds it or its child is still running");

        var guard = SessionLock.ProbeLiveness(SessionPath.For(directory));

        await Assert.That(guard.State).IsNotEqualTo(SessionLiveness.Held)
            .Because("a session the host let go must leave its directory free");
    }

    /// <summary>Waits for a condition, failing only on a hang.</summary>
    /// <param name="condition">The condition.</param>
    /// <param name="whatWentWrong">What a hang means here.</param>
    /// <returns>The wait.</returns>
    private static async Task WaitUntilAsync(Func<bool> condition, string whatWentWrong)
    {
        var waited = Stopwatch.StartNew();

        while (!condition())
        {
            // A hang detector, never a promptness claim: the bound is the suite's
            // own and nothing here asserts on how long the wait took.
            if (waited.Elapsed > TestDefaults.InProcessHang)
            {
                throw new TimeoutException($"{whatWentWrong} -- after {waited.Elapsed.TotalSeconds:F1} s.");
            }

            await Task.Delay(50);
        }
    }
}
