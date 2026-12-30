// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security.AccessControl;
using System.Text.Json.Nodes;
using BrowserAI.Background;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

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

        _ = await NavigateOkAsync(first.Client, directory);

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

        await Assert.That((bool?)snapshot["isError"]).IsNotEqualTo(true).Because(TextOf(snapshot));
        await Assert.That(child.ToolCallsReceived).Contains("browser_snapshot");
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(1)
            .Because("the call went to the child the session already had, and none was started");
        await Assert.That(rig.Host.Sessions.Find(directory)!.AttachedTo).IsEqualTo(second.Proxy.Connection);
    }

    [Test]
    public async Task ASessionAnotherOpenConnectionDrivesIsRefusedAndNothingReachesItsChild()
    {
        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var driving = await rig.ConnectAsync("the client that opened it");
        var directory = await OpenAsync(driving, sessions, "driven-elsewhere");

        _ = await NavigateOkAsync(driving.Client, directory);

        var other = await rig.ConnectAsync("another client");

        var refused = await other.CallAsync("browser_snapshot", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite naming a session another client drives",
        });

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(TextOf(refused)).IsEqualTo(
            SessionErrors.SessionDrivenByAnotherClient("browser_snapshot", directory, driving.Proxy.Connection.Conversation()));
        await Assert.That(sessions.SessionChildren.Single().ToolCallsReceived).DoesNotContain("browser_snapshot");

        // The session goes on serving the client that drives it.
        var served = await driving.CallAsync("browser_snapshot", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite's driving client, still served",
        });

        await Assert.That((bool?)served["isError"]).IsNotEqualTo(true).Because(TextOf(served));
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

        _ = await NavigateOkAsync(client.Client, directory);

        var closed = await client.CallAsync(SessionToolSurface.Close, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite closing its own browser before it goes",
        });

        await Assert.That((bool?)closed["isError"]).IsNotEqualTo(true).Because(TextOf(closed));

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

        _ = await NavigateOkAsync(client.Client, directory);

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

        _ = await NavigateOkAsync(client.Client, used);
        _ = await NavigateOkAsync(client.Client, left);

        var once = clock.GetUtcNow();

        // Each call is noted before its answer goes out, so nothing here waits.
        await Assert.That(Held(rig, used).LastUsedAt).IsEqualTo(once);
        await Assert.That(Held(rig, left).LastUsedAt).IsEqualTo(once);

        clock.AdvanceTicks(ShortPeriod.Ticks / 2);
        _ = await NavigateOkAsync(client.Client, used);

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

        _ = await NavigateOkAsync(client.Client, headless);
        _ = await NavigateOkAsync(client.Client, headed);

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

        _ = await NavigateOkAsync(client.Client, directory);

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

        _ = await NavigateOkAsync(first.Client, directory);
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

        var text = TextOf(resumed);

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(text);
        await Assert.That(text).Contains(SessionAnswers.KeptWhileItsClientWasAway);

        await Assert.That(text).StartsWith(SessionAnswers.AlreadyLive(browserUp: true, purposeChanged: false));
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(1).Because("the resume started no child");
        await Assert.That(rig.Host.Sessions.Find(directory)!.AttachedTo).IsEqualTo(second.Proxy.Connection);
    }

    /// <summary>
    /// A resume that hides the window of a kept session closes its browser and starts another. It does not say that the
    /// browser was kept as well.
    /// </summary>
    [Test]
    public async Task AResumeThatTakesOverAKeptSessionAndHidesItsWindowDoesNotSayItsBrowserWasKept()
    {
        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var first = await rig.ConnectAsync();
        var directory = await OpenAsync(first, sessions, "hidden-after-a-restart", headed: true);

        _ = await NavigateOkAsync(first.Client, directory);
        await first.EndAsync();

        var second = await rig.ConnectAsync();
        var resumed = await second.CallAsync(SessionToolSurface.Resume, ResumeArguments(directory, "the suite's client after a restart, which wants no window"));
        var text = TextOf(resumed);

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(text);
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(2);
        await Assert.That(text).Contains("This resume started a new browser server");
        await Assert.That(text).DoesNotContain(SessionAnswers.KeptWhileItsClientWasAway);
    }

    /// <summary>
    /// A session that is taken over was created by somebody else, whether its browser stays or is opened again. Its new
    /// client is told so, once.
    /// </summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AClientThatTakesASessionOverIsToldOnceThatItDidNotCreateIt(bool hidesItsWindow)
    {
        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var first = await rig.ConnectAsync("the client that created it");
        var directory = await OpenAsync(first, sessions, "taken-over", headed: hidesItsWindow);

        _ = await NavigateOkAsync(first.Client, directory);
        await first.EndAsync();

        var second = await rig.ConnectAsync("the client that takes it over");
        var resumed = await second.CallAsync(SessionToolSurface.Resume, ResumeArguments(directory, "the suite taking a session over"));

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(TextOf(resumed));
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(hidesItsWindow ? 2 : 1);
        await Assert.That(TextOf(resumed)).Contains(NotCreatedHere);

        var again = await second.CallAsync(SessionToolSurface.Resume, ResumeArguments(directory, "the suite resuming it once more"));

        await Assert.That((bool?)again["isError"]).IsNotEqualTo(true).Because(TextOf(again));
        await Assert.That(TextOf(again)).DoesNotContain(NotCreatedHere);

        var session = rig.Host.Sessions.Find(directory)!;

        await Assert.That(second.Proxy.Connection.HasCreated(session.Location.Key, session.Lock.Record.Created)).IsFalse();
    }

    /// <summary>
    /// The answer of an <c>init</c> or a resume is written once the session is open, and a destroy can come meanwhile.
    /// Nobody is told then that the session is ready.
    /// </summary>
    /// <remarks>
    /// An index that cannot be listed leaves a line in the log half way through the answer. There the session is torn down
    /// as a destroy does it.
    /// </remarks>
    [Test]
    [Arguments(SessionToolSurface.Init)]
    [Arguments(SessionToolSurface.Resume)]
    public async Task ASessionThatIsDestroyedWhileItsAnswerIsWrittenIsNotSaidToBeReady(string tool)
    {
        const string Name = "destroyed-while-answered";

        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var client = await rig.ConnectAsync();
        var directory = Path.Combine(sessions.Root, Name);
        var arguments = ResumeArguments(directory, "the suite asking for a session that goes meanwhile");
        var destroying = Task.CompletedTask;

        if (tool is SessionToolSurface.Resume)
        {
            _ = await OpenAsync(client, sessions, Name);
        }
        else
        {
            _ = arguments.Remove("why");
            arguments["purpose"] = "a session that goes before it is answered";
        }

        rig.Logs.Written = record =>
        {
            if (record.Message.StartsWith("The session index could not be listed", StringComparison.Ordinal)
                && rig.Host.Sessions.Find(directory) is { } session)
            {
                destroying = session.TearDownAsync(cutTheCloseShort: true).AsTask();
            }
        };

        var index = Directory.CreateDirectory(new SessionIndex(sessions.Environment.Paths, NullLogger.Instance).Root).FullName;
        JsonObject answer;

        using (DirectoryDenial.Apply(index, FileSystemRights.ListDirectory, InheritanceFlags.None, PropagationFlags.None))
        {
            answer = await client.CallAsync(tool, arguments);
        }

        rig.Logs.Written = null;
        await destroying;

        await Assert.That(TextOf(answer)).IsEqualTo(SessionErrors.SessionWasDeletedWhileTheCallWaited(directory, another: false));
        await Assert.That((bool?)answer["isError"]).IsTrue();
    }

    /// <summary>
    /// A resume that starts the browser can take longer than the time without a call after which the browser closes, and
    /// its client can go meanwhile. The countdown stands still until the resume is over.
    /// </summary>
    /// <remarks>
    /// The line that says that the session is open comes after its entry in the list of sessions, which a slow disk makes
    /// long, and before the start of the browser. The clock goes on there.
    /// </remarks>
    [Test]
    public async Task TheCountdownStandsStillForAsLongAsAResumeThatStartsTheBrowserRuns()
    {
        var clock = new ManualClock();
        var tabs = new FakeFirefoxTabs([]);

        await using var sessions = await NewSessionsAsync(child => child.Tools[TabRestore.TabsTool] = tabs.Behaviour(), clock: clock);

        // Marked as installed, so that the resume starts the browser.
        await InstallationMarker.WriteAsync(Path.Combine(sessions.Environment.Paths.BrowsersDirectory, $"firefox-{BrowserAiPaths.FirefoxRevision}"));

        await using var rig = await SessionHostRig.StartAsync(sessions);

        var first = await rig.ConnectAsync();
        var directory = Path.Combine(sessions.Root, "slow-to-resume");
        var opened = await first.CallAsync(SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the Firefox session whose resume takes long",
            ["browser"] = ProvisionedBrowsers.Firefox,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 1,
        });

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));
        await first.EndAsync();
        await AssertLetGoAsync(rig, directory, sessions.SessionChildren[^1]);

        var second = await rig.ConnectAsync();
        LiveSession? resumed = null;
        DateTimeOffset? closesAt = null;

        rig.Logs.Written = record =>
        {
            if (resumed is null
                && record.Message.StartsWith("Session open at ", StringComparison.Ordinal)
                && rig.Host.Sessions.Find(directory) is { } session)
            {
                resumed = session;
                closesAt = session.Idle!.ClosesAt;

                _ = session.DetachFrom(session.AttachedTo!);
                clock.Advance(session.Idle.Period);
            }
        };

        var arguments = ResumeArguments(directory, "the suite resuming the session, which takes long");

        arguments["idleMinutes"] = 1;

        var answer = await second.CallAsync(SessionToolSurface.Resume, arguments);

        rig.Logs.Written = null;

        await Assert.That(resumed).IsNotNull().Because(TextOf(answer));
        await Assert.That(closesAt).IsNull().Because("the countdown ran while the resume did");
        await Assert.That((bool?)answer["isError"]).IsNotEqualTo(true).Because(TextOf(answer));
        await Assert.That(rig.Host.Sessions.Find(directory)).IsSameReferenceAs(resumed);
        await Assert.That(sessions.SessionChildren[^1].HasStopped).IsFalse();

        // And it runs again from the end of the resume.
        await Assert.That(resumed!.Idle!.ClosesAt).IsEqualTo(clock.GetUtcNow() + resumed.Idle.Period);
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
            child.Tools[TabRestore.TabsTool] = tabs.Behaviour();
            child.Tools[TabRestore.RunCodeTool] = tabs.DocumentRead();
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

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));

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
        await Assert.That(TextOf(refused)).Contains("is held open by another process");

        ProcessIdentity.Terminate(holder.Id, holderCreated);

        await Assert.That(await ProcessIdentity.WaitUntilGoneAsync(holder.Id, holderCreated, TestDefaults.ProcessHang)).IsTrue();
        await Assert.That(FirefoxProfile.Inspect(profile).MayLaunch).IsTrue();

        var resumed = await creator.CallAsync(SessionToolSurface.Resume, ResumeArguments(directory, "the suite resuming once the profile is free"));
        var text = TextOf(resumed);

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(text);
        await Assert.That(text).DoesNotContain(NotCreatedHere);

        // The control: a connection that did not create the session is told.
        await CloseAsync(creator, directory, "the suite closing the session before its client goes");
        await creator.EndAsync();
        await AssertLetGoAsync(rig, directory, sessions.SessionChildren[^1]);

        var other = await rig.ConnectAsync("a client that did not create the session");
        var theirs = await other.CallAsync(SessionToolSurface.Resume, ResumeArguments(directory, "the suite resuming a session another client made"));
        var told = TextOf(theirs);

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

        _ = await NavigateOkAsync(first.Client, directory);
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

        var heldText = TextOf(held);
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

        var text = TextOf(same);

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
        await Assert.That(TextOf(refused)).IsEqualTo(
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
            .IsEqualTo((tool, Reason, SessionStore.Failed, TextOf(refused)));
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
            .IsEqualTo((tool, string.Empty, SessionStore.Failed, TextOf(refused)));
    }

    /// <summary>
    /// An init has no reason of its own and says in its purpose what it is for. A refusal that comes before the call has
    /// looked at the session logs that too.
    /// </summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AnInitThatIsRefusedForItsArgumentsIsInTheLogWithItsPurpose(bool unknown)
    {
        const string Purpose = "the suite naming an open session in an init";

        await using var sessions = await NewSessionsAsync();
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var client = await rig.ConnectAsync();
        var directory = await OpenAsync(client, sessions, "init-with-wrong-arguments");
        var rows = (await RecordedSession.LogOfAsync(directory)).Count;
        var arguments = ResumeArguments(directory, "taken out below");

        _ = arguments.Remove("why");
        arguments["purpose"] = Purpose;

        if (unknown)
        {
            arguments["colour"] = "an argument that no tool has";
        }
        else
        {
            _ = arguments.Remove(RunSettingNames.Headed);
        }

        var refused = await client.CallAsync(SessionToolSurface.Init, arguments);
        var log = await RecordedSession.LogOfAsync(directory);

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(log.Count).IsEqualTo(rows + 1);
        await Assert.That((log[^1].Tool, log[^1].Why, log[^1].Outcome, log[^1].Failure))
            .IsEqualTo((SessionToolSurface.Init, Purpose, SessionStore.Failed, TextOf(refused)));
    }

    [Test]
    public async Task AChildsProgressReachesTheConnectionThatDrivesItsSessionNow()
    {
        await using var sessions = await NewSessionsAsync(
            child => child.Tools["browser_snapshot"] = new FakeToolBehaviour { ProgressUpdates = 2 });

        await using var rig = await SessionHostRig.StartAsync(sessions);

        var first = await rig.ConnectAsync();
        var directory = await OpenAsync(first, sessions, "progress-after-a-takeover");

        _ = await NavigateOkAsync(first.Client, directory);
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

        await Assert.That((bool?)answered["isError"]).IsNotEqualTo(true).Because(TextOf(answered));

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
            throw new InvalidOperationException($"The rig could not open '{directory}': {TextOf(answer)}");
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
            throw new InvalidOperationException($"The close of '{directory}' failed: {TextOf(closed)}");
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
}
