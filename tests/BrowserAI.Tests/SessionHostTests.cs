// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Text.Json.Nodes;
using BrowserAI.Coordination;
using BrowserAI.Hosting;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The session host: one set of sessions served to several connections, sessions that outlive the
/// connection that opened them, and the rules that let one go. Everything runs in this process.
/// </summary>
internal sealed class SessionHostTests
{
    /// <summary>An idle period the manual clock is advanced past; it never passes by itself.</summary>
    private static readonly TimeSpan ShortPeriod = TimeSpan.FromSeconds(30);

    /// <summary>What a resume says to a connection that did not create the session it opens.</summary>
    private const string NotCreatedHere = "NOTE: you are driving a session this connection did not create";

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
    /// Claude Code 2.1.358 re-dials a server that ended and calls a tool before it lists the tools again.
    /// A relay lists for its client, so only this rig, with no relay in front of the host, meets that here.
    /// </summary>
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

        // The session goes on serving the client that drives it.
        var served = await driving.CallAsync("browser_snapshot", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite's driving client, still served",
        });

        await Assert.That((bool?)served["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(served));
    }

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

    [Test]
    public async Task ASessionTheCallerClosedIsLetGoWhenItsClientGoes()
    {
        await using var sessions = await NewSessionsAsync();

        await using var rig = await SessionHostRig.StartAsync(sessions);

        var client = await rig.ConnectAsync();
        var directory = await OpenAsync(client, sessions, "closed-then-left");

        await NavigateAsync(client, directory);

        var closed = await client.CallAsync(SessionToolSurface.Close, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite closing its own browser before it goes",
        });

        await Assert.That((bool?)closed["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(closed));

        // The close alone frees the browsers: a refused reinstall tells its caller to close, and that has
        // to be enough.
        await Assert.That(await sessions.BrowsersAreFreeAsync()).IsTrue();

        await client.EndAsync();

        await AssertLetGoAsync(rig, directory, sessions.SessionChildren.Single());

        await Assert.That(await sessions.BrowsersAreFreeAsync()).IsTrue();
    }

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

        // One tick short of the period since the last call.
        clock.AdvanceTicks(ShortPeriod.Ticks - ManualClock.OneTick);

        await Assert.That(rig.Host.Sessions.Find(directory)).IsNotNull();
        await Assert.That(child.HasStopped).IsFalse();

        // In a loop: the call's in-flight scope is released after its answer is on the wire, and an
        // advance that lands before that starts the timer again for a whole period.
        await WaitUntilAsync(
            () =>
            {
                clock.Advance(ShortPeriod);
                return rig.Host.Sessions.Find(directory) is null;
            },
            "the idle close of a session whose client went never let it go");

        await AssertLetGoAsync(rig, directory, child);
    }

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
    /// This is what the sessions page reads. The time is the idle timer's own deadline, on the rig's clock.
    /// </summary>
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

        // Waited for below, because the timer starts when the call's own scope is released, after its answer.
        var idleCloseAt = clock.GetUtcNow() + ShortPeriod;

        // A visible window has a longer period than a hidden one, in this proportion.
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

        // Many looks with the window open.
        for (var look = 0; look < 10; look++)
        {
            clock.Advance(LiveSession.DetachedWindowLook);
        }

        await Assert.That(rig.Host.Sessions.Find(directory)).IsNotNull()
            .Because("its window is still open, and these looks take far less time than a visible session may stand idle");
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
        await Assert.That(text).Contains(SessionAnswers.KeptWhileItsClientWasAway);

        await Assert.That(text).StartsWith(SessionAnswers.AlreadyLive(browserUp: true, purposeChanged: false));
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(1).Because("the resume started no child");
        await Assert.That(rig.Host.Sessions.Find(directory)!.AttachedTo).IsEqualTo(second.Proxy.Connection);
    }

    /// <summary>
    /// A resume tears the closed session down before it opens it again, so who created it must not be lost
    /// when the second half is refused.
    /// </summary>
    /// <remarks>
    /// A probe holds the profile the way Firefox does, with <c>parent.lock</c> open and shared with nobody,
    /// so the refusal is the launch's own check and not a matter of timing.
    /// </remarks>
    [Test]
    public async Task AResumeAfterOneRefusedForAHeldProfileStillKnowsWhichConnectionCreatedTheSession()
    {
        var tabs = new FakeFirefoxTabs([("Reopened page", "http://127.0.0.1:54321/reopened?tab=1")]);

        await using var sessions = await NewSessionsAsync(child =>
        {
            child.Tools[FirefoxRestore.TabsTool] = tabs.Behaviour();
            child.Tools[FirefoxRestore.RunCodeTool] = tabs.DocumentRead();
        });

        // Marked as installed, so that the resume starts the browser.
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

        // Closed, so that the resume below tears the session down and opens it again.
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

        // The control: a connection that did not create the session is told.
        await CloseAsync(creator, directory, "the suite closing the session before its client goes");
        await creator.EndAsync();
        await AssertLetGoAsync(rig, directory, sessions.SessionChildren[^1]);

        var other = await rig.ConnectAsync("a client that did not create the session");
        var theirs = await other.CallAsync(SessionToolSurface.Resume, ResumeArguments(directory, "the suite resuming a session another client made"));
        var told = HostConnection.TextOf(theirs);

        await Assert.That((bool?)theirs["isError"]).IsNotEqualTo(true).Because(told);
        await Assert.That(told).Contains(NotCreatedHere);
    }

    /// <summary>A resume of a kept session follows the rules of a resume of a live one.</summary>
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

    /// <summary>The person who reads the log learns from it what another client tried, and why.</summary>
    [Test]
    [Arguments(SessionToolSurface.Init, "directory")]
    [Arguments(SessionToolSurface.Resume, "directory")]
    [Arguments(SessionToolSurface.Destroy, "directory")]
    [Arguments(SessionToolSurface.ChangePurpose, SessionToolSurface.SessionParameter)]
    [Arguments(SessionToolSurface.Close, SessionToolSurface.SessionParameter)]
    public async Task ACallThatIsRefusedForTheClientThatDrivesTheSessionIsInTheSessionsLog(string tool, string names)
    {
        const string Reason = "the suite naming a session another client drives";

        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var driving = await rig.ConnectAsync("the client that opened it");
        var directory = await OpenAsync(driving, sessions, "refused-and-recorded");
        var other = await rig.ConnectAsync("another client");

        // An init says in the purpose what a session is for, and has no other reason. A change of purpose has both.
        var arguments = ResumeArguments(directory, Reason);

        if (tool is SessionToolSurface.Init)
        {
            _ = arguments.Remove("why");
            arguments["purpose"] = Reason;
        }
        else if (tool is not SessionToolSurface.Resume)
        {
            arguments = new JsonObject { [names] = directory, ["why"] = Reason };

            if (tool is SessionToolSurface.ChangePurpose)
            {
                arguments["purpose"] = "a purpose that is not to be recorded";
            }
        }

        var refused = await other.CallAsync(tool, arguments);
        var row = (await RecordedSession.LogOfAsync(directory))[^1];

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That((row.Tool, row.Why, row.Outcome, row.Failure))
            .IsEqualTo((tool, Reason, SessionStore.Failed, HostConnection.TextOf(refused)));
        await Assert.That(rig.Host.Sessions.Find(directory)).IsNotNull();
    }

    /// <summary>The refusals that come before a call has looked at the session.</summary>
    [Test]
    [Arguments(SessionToolSurface.Resume, "directory")]
    [Arguments(SessionToolSurface.Destroy, "directory")]
    [Arguments(SessionToolSurface.ChangePurpose, SessionToolSurface.SessionParameter)]
    [Arguments(SessionToolSurface.Close, SessionToolSurface.SessionParameter)]
    [Arguments(SessionToolSurface.CatchUp, SessionToolSurface.SessionParameter)]
    public async Task ACallWithoutAReasonIsInTheLogOfTheOpenSessionItNames(string tool, string names)
    {
        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var client = await rig.ConnectAsync();
        var directory = await OpenAsync(client, sessions, "asked-without-a-reason");
        var arguments = new JsonObject { [names] = directory };

        if (tool is SessionToolSurface.ChangePurpose)
        {
            arguments["purpose"] = "a purpose that is not to be recorded";
        }

        var refused = await client.CallAsync(tool, arguments);
        var row = (await RecordedSession.LogOfAsync(directory))[^1];

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That((row.Tool, row.Why, row.Outcome, row.Failure))
            .IsEqualTo((tool, string.Empty, SessionStore.Failed, HostConnection.TextOf(refused)));
    }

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

        // A notification may land after the result of the call that caused it.
        int progress() => second.Client.FramesReceived
            .Select(System.Text.Encoding.UTF8.GetString)
            .Count(frame => frame.Contains("notifications/progress", StringComparison.Ordinal)
                && frame.Contains("takeover-progress", StringComparison.Ordinal));

        await second.Client.ReadUntilAsync(() => progress() >= 2);

        await Assert.That(progress()).IsEqualTo(2);
    }

    /// <summary>
    /// Sessions whose children answer every tool these tests call, with none opened up front. The close is
    /// among them because the shutdown logs a close that fails.
    /// </summary>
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

    /// <summary>Closes a session's browser and keeps the session.</summary>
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

    /// <summary>A resume that asks for the settings a headless session was opened with.</summary>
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

    private static HeldSession Held(SessionHostRig rig, string directory) =>
        rig.Host.Sessions.Held().Single(session => string.Equals(
            Path.GetFullPath(session.Directory),
            Path.GetFullPath(directory),
            StringComparison.OrdinalIgnoreCase));

    private static async Task AssertLetGoAsync(SessionHostRig rig, string directory, FakePlaywrightChild child)
    {
        await WaitUntilAsync(
            () => rig.Host.Sessions.Find(directory) is null && child.HasStopped,
            "the session was not let go: the host still holds it or its child is still running");

        var guard = SessionLock.ProbeLiveness(SessionPath.For(directory));

        await Assert.That(guard.State).IsNotEqualTo(SessionLiveness.Held)
            .Because("a session the host let go must leave its directory free");
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string whatWentWrong)
    {
        var waited = Stopwatch.StartNew();

        while (!condition())
        {
            // A hang detector. Nothing asserts on how long the wait took.
            if (waited.Elapsed > TestDefaults.InProcessHang)
            {
                throw new TimeoutException($"{whatWentWrong} -- after {waited.Elapsed.TotalSeconds:F1} s.");
            }

            await Task.Delay(50);
        }
    }
}
