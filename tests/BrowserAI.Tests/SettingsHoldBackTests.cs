// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Security.AccessControl;
using System.Text;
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
/// The settings that every <c>init</c> and <c>resume</c> has to state, and the call that is held back once
/// because it changes them or keeps a browser open for longer than usual.
/// </summary>
/// <remarks>
/// A held-back call names each setting that differs, with both values. The caller can then send the last run's
/// settings or the same call again, which both go through at once, or another set, which is held back once more.
/// </remarks>
internal sealed class SettingsHoldBackTests
{
    /// <summary>The idle time of a hidden browser here. The clock is moved by hand, so nothing waits for it.</summary>
    private static readonly TimeSpan ShortPeriod = TimeSpan.FromMilliseconds(800);

    /// <summary>A viewport that is not the default, so that a call that leaves it out asks for something else.</summary>
    private const string OtherViewport = "1280x720";

    /// <summary>A locale that is not this machine's.</summary>
    private static readonly string OtherLocale = BrowserConfiguration.HostLocale == "de-CH" ? "fr-CH" : "de-CH";

    [Test]
    public async Task AnInitOrResumeThatLeavesOutAStatedSettingIsRefusedNamingEveryOneAndCreatesNothing()
    {
        await using var rig = await SessionsAsync(new ManualClock());
        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var directory = Path.Combine(rig.Root, "four-settings");

        var refused = await CallAsync(harness, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session whose init leaves two settings out",
            [RunSettingNames.Headed] = false,
            [RunSettingNames.CaptureNetwork] = false,
        });

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(TextOf(refused)).IsEqualTo(SessionErrors.SettingsNotStated(SessionToolSurface.Init, [RunSettingNames.Transcript, IdleSetting.ParameterName]));
        await Assert.That(TextOf(refused)).StartsWith(
            "browserai_init requires 'headed', 'transcript', 'captureNetwork' and 'idleMinutes' on every call, and this one left out 'transcript' and 'idleMinutes'. Nothing was done.");
        await Assert.That(Directory.Exists(directory)).IsFalse()
            .Because("a refused init created the directory");

        await OpenAsync(harness, directory, Settings(headed: false));

        var resumed = await CallAsync(harness, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "a resume that leaves out whether it wants a window",
            [RunSettingNames.Transcript] = false,
            [RunSettingNames.CaptureNetwork] = false,
            [IdleSetting.ParameterName] = 10,
        });

        await Assert.That((bool?)resumed["isError"]).IsTrue();
        await Assert.That(TextOf(resumed)).IsEqualTo(SessionErrors.SettingsNotStated(SessionToolSurface.Resume, [RunSettingNames.Headed]));
    }

    /// <summary>
    /// Updates wait while a browser is open, so an init is held back only when it keeps one open for longer than
    /// usual.
    /// </summary>
    [Test]
    public async Task AnInitWithALongerIdleTimeIsHeldBackOnceWithTheWarningAndNothingElseAtInitIs()
    {
        await using var rig = await SessionsAsync(new ManualClock());
        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var longer = Path.Combine(rig.Root, "longer-idle");
        var asked = Settings(headed: false, idle: 240);

        var held = await CallAsync(harness, SessionToolSurface.Init, InitArguments(longer, asked));

        await Assert.That((bool?)held["isError"]).IsTrue();
        await Assert.That(TextOf(held)).IsEqualTo(SessionErrors.LongerIdleHeldBack(Run(asked)));
        await Assert.That(TextOf(held)).StartsWith("Held back once, and the call is valid: it sets a longer idle time than the default");
        await Assert.That(TextOf(held)).Contains(
            "Updates wait while this browser is open. "
            + "BrowserAI installs an update on its own only once every session's browser has closed; a browser with no window closes after 10 minutes by default, and this one after 240 minutes in which no call names the session, or when browserai_close closes it. "
            + "The person can still choose Install now, which closes this browser and installs at once.");
        await Assert.That(TextOf(held)).EndsWith("\nTo go without a longer time, send it with idleMinutes: 10 or less.\nIf you meant it, send exactly the same call again and it will go through.");
        await Assert.That(Directory.Exists(longer)).IsFalse()
            .Because("a held-back init created the directory");

        // Another longer time is another set, and is held back once too.
        var other = await CallAsync(harness, SessionToolSurface.Init, InitArguments(longer, Settings(headed: false, idle: IdleSetting.NeverWord)));

        await Assert.That((bool?)other["isError"]).IsTrue();
        await Assert.That(TextOf(other)).Contains("a browser with no window closes after 10 minutes by default, and with \"never\" this one stays open until browserai_close closes it.");

        // The same call as the one just held back goes through.
        _ = await CallAsync(harness, SessionToolSurface.Init, InitArguments(longer, Settings(headed: false, idle: IdleSetting.NeverWord)));

        await Assert.That(Directory.Exists(longer)).IsTrue()
            .Because("the same call sent again after its hold-back did not go through");

        // A window, a transcript and a capture, with the usual idle time.
        var everything = Path.Combine(rig.Root, "everything-at-init");
        var opened = await CallAsync(harness, SessionToolSurface.Init, InitArguments(everything, Settings(headed: true, transcript: true, captureNetwork: true, idle: 60)));

        await Assert.That((bool?)opened["isError"]).IsFalse()
            .Because("an init was held back for something other than a longer idle time");
    }

    [Test]
    public async Task AResumeThatChangesSettingsIsHeldBackOnceNamingEachDifferenceAndTheSameCallGoesThrough()
    {
        await using var rig = await SessionsAsync(new ManualClock());
        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var directory = Path.Combine(rig.Root, "changed-settings");
        var first = Settings(headed: false, viewport: OtherViewport, locale: OtherLocale);

        await OpenAsync(harness, directory, first);
        _ = await NavigateAsync(harness, directory, "the call that starts the browser");
        _ = await CallAsync(harness, SessionToolSurface.Close, new JsonObject { ["session"] = directory, ["why"] = "the suite closing the browser before it resumes" });

        var asked = Settings(headed: true, idle: 60);
        var held = await CallAsync(harness, SessionToolSurface.Resume, ResumeArguments(directory, asked));

        await Assert.That((bool?)held["isError"]).IsTrue();
        await Assert.That(TextOf(held)).IsEqualTo(SessionErrors.SettingsHeldBack(
            [
                new SettingDifference(RunSettingNames.Headed, "false", "true", LeftOut: false),
                new SettingDifference(IdleSetting.ParameterName, "10", "60", LeftOut: false),
                new SettingDifference(RunSettingNames.Viewport, $"'{OtherViewport}'", $"'{BrowserConfiguration.DefaultViewport}'", LeftOut: true),
                new SettingDifference(RunSettingNames.Locale, $"'{OtherLocale}'", $"'{BrowserConfiguration.HostLocale}'", LeftOut: true),
            ],
            Run(first),
            Run(asked),
            ResumeFinds.NotLive));

        // The sentences are written out here too: compared only with the method that makes them, a false one
        // would pass.
        var text = TextOf(held);

        await Assert.That(text).StartsWith("Held back once, and the call is valid: its settings differ from those of the session's last run, and BrowserAI holds a change back so that it is a choice and not an accident.\nWhat differs:\n");
        await Assert.That(text).Contains("- headed: the last run had false, this call asks for true\n");
        await Assert.That(text).Contains($"- viewport: the last run had '{OtherViewport}', this call asks for '{BrowserConfiguration.DefaultViewport}' (the default, because the call left it out)\n");
        await Assert.That(text).EndsWith(
            "The call opens the session with these settings.\n"
            + $"To keep the last run's settings, send them instead: headed: false, transcript: false, captureNetwork: false, idleMinutes: 10, viewport: '{OtherViewport}', locale: '{OtherLocale}'.\n"
            + "If you meant it, send exactly the same call again and it will go through.");
        await Assert.That(text).DoesNotContain("Updates wait")
            .Because("an hour for a visible window is its default, and the warning is for a longer time");

        // The same call goes through, with a window.
        var opened = await CallAsync(harness, SessionToolSurface.Resume, ResumeArguments(directory, asked));

        await Assert.That((bool?)opened["isError"]).IsFalse();
        await Assert.That(TextOf(opened)).Contains("  headed: true -- this run's browser has a visible window\n");

        // Another set is held back again. It asks for a transcript too, because a call that only hides the
        // window goes through at once.
        var again = await CallAsync(harness, SessionToolSurface.Resume, ResumeArguments(directory, Settings(headed: false, transcript: true)));

        await Assert.That((bool?)again["isError"]).IsTrue();
        await Assert.That(TextOf(again)).Contains("- headed: the last run had true, this call asks for false\n");
        await Assert.That(TextOf(again)).Contains("The session's browser has not started yet, so it starts with these settings: at the call that goes through in a Firefox session or one that acts as a phone or a tablet, and at the first browser call after it in any other. "
            + "If it has started by the time the call comes again, the call closes it first, and a clean close keeps its logins, cookies, storage, tabs and history.\n");
    }

    /// <summary>
    /// The browser gets a clean close before the session opens again, or it would lose its logins and tabs.
    /// </summary>
    [Test]
    public async Task ALiveSessionsBrowserIsClosedCleanlyAndOpenedWithTheNewSettingsWhenTheSameCallIsSentAgain()
    {
        var clock = new ManualClock();

        await using var rig = await SessionsAsync(clock);
        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var directory = Path.Combine(rig.Root, "switched");

        await OpenAsync(harness, directory, Settings(headed: false));
        _ = await NavigateAsync(harness, directory, "the call that starts the browser");

        // The call lets go of the countdown after its answer is out. Until then the updater's list gives a whole period from
        // now, which is what the end of this test asks for too, so the countdown itself is asked.
        await WaitUntilAsync(() => harness.Host.Sessions.Find(directory)!.Idle!.ClosesAt is not null, "the call that started the browser never let go of the countdown");

        var before = rig.SessionChildren[^1];
        var asked = Settings(headed: true, idle: 60);

        clock.Advance(ShortPeriod / 2);

        var held = await CallAsync(harness, SessionToolSurface.Resume, ResumeArguments(directory, asked));

        await Assert.That((bool?)held["isError"]).IsTrue();
        await Assert.That(TextOf(held)).Contains("The call closes the session's browser and opens it again with these settings, and a clean close keeps its logins, cookies, storage, tabs and history.\n");

        // The countdown did start again. The answer of an already live session says so, and this one does not.
        await Assert.That(TextOf(held)).DoesNotContain("idle countdown again");

        // Nothing changed: the same browser, no close sent. Only the countdown moved.
        await Assert.That(before.HasStopped).IsFalse();
        await Assert.That(before.ToolCallsReceived).DoesNotContain(LiveSession.BrowserCloseTool);
        await Assert.That(harness.Host.Sessions.Countdowns().Single().ClosesAt).IsEqualTo(clock.GetUtcNow() + ShortPeriod)
            .Because("a held-back call named the live session and did not start its countdown again");

        var switched = await CallAsync(harness, SessionToolSurface.Resume, ResumeArguments(directory, asked));

        await Assert.That((bool?)switched["isError"]).IsFalse();
        await Assert.That(before.ToolCallsReceived).Contains(LiveSession.BrowserCloseTool)
            .Because("the browser was not asked to close itself before the session was opened again");
        await WaitUntilAsync(() => before.HasStopped, "the old browser server was never ended");

        var after = rig.SessionChildren[^1];

        await Assert.That(after).IsNotSameReferenceAs(before);
        await Assert.That((bool?)(await ConfigOfAsync(rig.Launches[^1]))["browser"]?["launchOptions"]?["headless"]).IsFalse();

        var record = (await SessionLock.ReadRecordAsync(SessionPath.For(directory)))!;

        await Assert.That(record.ClosedHistory[^1].Value.Cause).IsEqualTo(SessionCloseCause.SettingsChanged);
        await Assert.That(record.SettingsHistory[^1].Value).IsEqualTo(Run(asked).Write());

        var text = TextOf(switched);

        await Assert.That(text).Contains("to open again with new settings, for a browserai_resume call from this conversation, which gave the reason \"the suite resuming with other settings\".");
        await Assert.That(text.TrimEnd('\n')).EndsWith(SettingsHoldBack.HeadedHint);
    }

    /// <summary>
    /// A resume with other settings closes the session before it opens it again. When it cannot open it, the caller hears
    /// that the browser it had is gone.
    /// </summary>
    [Test]
    [Arguments("the record cannot be opened")]
    [Arguments("the browser server does not start")]
    public async Task AResumeThatClosedTheSessionAndCannotOpenItAgainSaysThatItIsClosed(string why)
    {
        await using var rig = await SessionsAsync(new ManualClock());
        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var directory = Path.Combine(rig.Root, "closed-and-not-opened-again");

        await OpenAsync(harness, directory, Settings(headed: true));
        _ = await NavigateAsync(harness, directory, "the call that starts the browser");

        // A resume that only hides the window goes through at once.
        var asked = ResumeArguments(directory, Settings(headed: false));
        var before = rig.SessionChildren[^1];
        JsonObject refused;

        if (why is "the browser server does not start")
        {
            rig.RefuseTheNextChild("spawn EFTYPE");
            refused = await CallAsync(harness, SessionToolSurface.Resume, asked);
        }
        else
        {
            using (DirectoryDenial.Apply(directory, FileSystemRights.CreateFiles, InheritanceFlags.None, PropagationFlags.None))
            {
                refused = await CallAsync(harness, SessionToolSurface.Resume, asked);
            }
        }

        await Assert.That((bool?)refused["isError"]).IsTrue().Because(TextOf(refused));
        await Assert.That(before.ToolCallsReceived).Contains(LiveSession.BrowserCloseTool);
        await Assert.That(TextOf(refused)).EndsWith(" The session was open, and this call had already closed it to open it again with other settings, so it is closed now.");
    }

    [Test]
    public async Task TheLastRunsSettingsAsTheHoldBackWritesThemGoThroughAtOnce()
    {
        await using var rig = await SessionsAsync(new ManualClock());
        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var directory = Path.Combine(rig.Root, "kept-as-it-was");
        var first = Settings(headed: false, viewport: OtherViewport);

        await OpenAsync(harness, directory, first);
        _ = await NavigateAsync(harness, directory, "the call that starts the browser");

        var held = await CallAsync(harness, SessionToolSurface.Resume, ResumeArguments(directory, Settings(headed: false)));

        await Assert.That(TextOf(held)).Contains($"\nTo keep the last run's settings, send them instead: headed: false, transcript: false, captureNetwork: false, idleMinutes: 10, viewport: '{OtherViewport}'.\n");

        // Exactly that list, as a call.
        var kept = await CallAsync(harness, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite keeping the last run's settings",
            [RunSettingNames.Headed] = false,
            [RunSettingNames.Transcript] = false,
            [RunSettingNames.CaptureNetwork] = false,
            [IdleSetting.ParameterName] = 10,
            [RunSettingNames.Viewport] = OtherViewport,
        });

        await Assert.That((bool?)kept["isError"]).IsFalse();
        await Assert.That(TextOf(kept)).StartsWith(SessionAnswers.AlreadyLive(browserUp: true, purposeChanged: false));
    }

    /// <summary>
    /// Another held-back call and other calls in between make BrowserAI forget nothing. A call that went through
    /// is used up, so a change that is made, undone and asked for again is held back again.
    /// </summary>
    [Test]
    public async Task EveryHeldBackCallIsRememberedUntilItHasGoneThrough()
    {
        await using var rig = await SessionsAsync(new ManualClock());
        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var directory = Path.Combine(rig.Root, "remembered");
        var made = Settings(headed: false);
        var recording = Settings(headed: false, transcript: true);
        var smaller = Settings(headed: false, viewport: OtherViewport);

        await OpenAsync(harness, directory, made);

        foreach (var asked in new[] { recording, smaller })
        {
            await Assert.That(TextOf(await CallAsync(harness, SessionToolSurface.Resume, ResumeArguments(directory, asked)))).StartsWith(SettingsHoldBack.HeldBackOnce);
        }

        _ = await NavigateAsync(harness, directory, "another call in between");

        // Settings the session already has go through at once, and neither of the two is forgotten.
        await Assert.That((bool?)(await CallAsync(harness, SessionToolSurface.Resume, ResumeArguments(directory, made)))["isError"]).IsFalse();

        var through = await CallAsync(harness, SessionToolSurface.Resume, ResumeArguments(directory, recording));

        await Assert.That((bool?)through["isError"]).IsFalse().Because(TextOf(through));

        // Back to what it was, which is a change of its own, and then the same change again.
        await Assert.That(TextOf(await CallAsync(harness, SessionToolSurface.Resume, ResumeArguments(directory, made)))).StartsWith(SettingsHoldBack.HeldBackOnce);
        await Assert.That((bool?)(await CallAsync(harness, SessionToolSurface.Resume, ResumeArguments(directory, made)))["isError"]).IsFalse();
        await Assert.That(TextOf(await CallAsync(harness, SessionToolSurface.Resume, ResumeArguments(directory, recording)))).StartsWith(SettingsHoldBack.HeldBackOnce)
            .Because("a change that went through, was undone and is asked for again is a choice made again");

        // The other one is still remembered.
        var other = await CallAsync(harness, SessionToolSurface.Resume, ResumeArguments(directory, smaller));

        await Assert.That((bool?)other["isError"]).IsFalse().Because(TextOf(other));
    }

    /// <summary>
    /// A repeat counts only when it was sent after its caller could have read the first answer. The session's store
    /// is locked here, so that neither call is answered before both have arrived.
    /// </summary>
    [Test]
    public async Task TwoEqualCallsSentSideBySideAreBothHeldBack()
    {
        await using var sessions = await SessionsAsync(new ManualClock());
        await using var background = await BackgroundServerRig.StartAsync(sessions: sessions);
        using var relay = await background.ConnectARelayAsync();

        var directory = SessionPath.For(Path.Combine(sessions.Root, "side-by-side"));
        var opened = await relay.RequestAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Init,
            ["arguments"] = InitArguments(directory.FullPath, Settings(headed: false)),
        });

        await Assert.That(opened.IsToolError).IsFalse().Because(opened.Text);

        JsonObject change() => new()
        {
            ["name"] = SessionToolSurface.Resume,
            ["arguments"] = ResumeArguments(directory.FullPath, Settings(headed: false, transcript: true)),
        };

        using (var writer = SqliteDatabase.OpenForWriting(directory.DataFile))
        {
            writer.Execute("BEGIN IMMEDIATE;");

            foreach (var id in new[] { "one", "two" })
            {
                await relay.SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = "tools/call", ["params"] = change() }.ToJsonString());
            }

            // A connection's messages are taken in order, so when this one is answered both calls have come, and
            // neither has been answered.
            await relay.SendAsync("""{"jsonrpc":"2.0","id":"barrier","method":"ping"}""");
            await Assert.That((await relay.AnswerToAsync("barrier")).Before).IsEmpty();

            writer.Execute("COMMIT;");
        }

        var (second, before) = await relay.AnswerToAsync("two");
        var first = before.SingleOrDefault(static frame => frame.IdText is "one") ?? (await relay.AnswerToAsync("one")).Answer;

        await Assert.That(first.ToolText).StartsWith(SettingsHoldBack.HeldBackOnce);
        await Assert.That(second.ToolText).IsEqualTo(first.ToolText);

        var through = await relay.RequestAsync("tools/call", change());

        await Assert.That(through.IsToolError).IsFalse().Because(through.Text);

        // The rule itself: a call that came before the answer went out is no repeat, whenever it is judged.
        var held = new HeldBackCalls();
        var call = HeldBackCall.OfAResume(directory.Key, Run(Settings(headed: false, transcript: true)), []);

        held.Tell(call, moment: 5);

        await Assert.That(held.WasTold(call, came: 4)).IsFalse();
        await Assert.That(held.WasTold(call, came: 6)).IsTrue();
    }

    /// <summary>
    /// The relay can have read a call before its app had the warning about an equal one, and pass it on after the word that
    /// the app has that warning. It goes by the number that the relay read it under, and is held back too.
    /// </summary>
    [Test]
    public async Task ACallThatWasReadBeforeTheWarningWasWrittenIsHeldBackToo()
    {
        await using var sessions = await SessionsAsync(new ManualClock());
        await using var background = await BackgroundServerRig.StartAsync(sessions: sessions);
        using var relay = await background.ConnectARelayAsync();

        var directory = SessionPath.For(Path.Combine(sessions.Root, "read-meanwhile"));
        var opened = await relay.RequestAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Init,
            ["arguments"] = InitArguments(directory.FullPath, Settings(headed: false)),
        });

        await Assert.That(opened.IsToolError).IsFalse().Because(opened.Text);

        relay.ReceivesResults = false;

        var first = await resumeAsync(11);

        await Assert.That(first.ToolText).StartsWith(SettingsHoldBack.HeldBackOnce);

        // Its app had the warning when the relay had read twelve messages.
        await relay.SendAsync(BackgroundPipeClient.ResultReceived("\"11\"", received: true, read: 12));
        await Assert.That((await resumeAsync(12)).ToolText).IsEqualTo(first.ToolText);
        await relay.SendAsync(BackgroundPipeClient.ResultReceived("\"12\"", received: true, read: 12));

        var through = await resumeAsync(13);

        await Assert.That(through.IsToolError).IsFalse().Because(through.Text);

        async Task<WireFrame> resumeAsync(int number)
        {
            var id = number.ToString(CultureInfo.InvariantCulture);

            await relay.SendAsync(new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["method"] = RelayProtocol.Arrived,
                ["params"] = new JsonObject { ["requestId"] = id, ["at"] = 0, ["number"] = number },
            }.ToJsonString());
            await relay.SendAsync(new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["method"] = "tools/call",
                ["params"] = new JsonObject
                {
                    ["name"] = SessionToolSurface.Resume,
                    ["arguments"] = ResumeArguments(directory.FullPath, Settings(headed: false, transcript: true)),
                },
            }.ToJsonString());

            return (await relay.AnswerToAsync(id)).Answer;
        }
    }

    /// <summary>Whoever is on another connection has not read the warning.</summary>
    [Test]
    public async Task TheSameChangedCallGoesThroughOnlyOnTheConnectionThatWasHeldBack()
    {
        await using var sessions = await SessionsAsync(new ManualClock());
        await using var host = await SessionHostRig.StartAsync(sessions);

        var first = await host.ConnectAsync("the first client");
        var directory = Path.Combine(sessions.Root, "two-connections");
        var asked = Settings(headed: true, idle: 60);

        await OpenAsync(first, directory, Settings(headed: false));
        _ = await first.CallAsync("browser_navigate", NavigateArguments(directory, "the call that starts the browser"));

        var heldOnFirst = await first.CallAsync(SessionToolSurface.Resume, ResumeArguments(directory, asked));

        await Assert.That((bool?)heldOnFirst["isError"]).IsTrue();

        // The first client goes with the browser up, so the session is kept for the next one.
        await first.EndAsync();

        var second = await host.ConnectAsync("the second client");
        var heldOnSecond = await second.CallAsync(SessionToolSurface.Resume, ResumeArguments(directory, asked));

        await Assert.That((bool?)heldOnSecond["isError"]).IsTrue()
            .Because("a call held back on one connection went through on another");
        await Assert.That(TextOf(heldOnSecond)).StartsWith(SettingsHoldBack.HeldBackOnce);

        var through = await second.CallAsync(SessionToolSurface.Resume, ResumeArguments(directory, asked));

        await Assert.That((bool?)through["isError"]).IsFalse();
        await Assert.That(TextOf(through)).Contains("  headed: true -- this run's browser has a visible window\n");
    }

    /// <summary>The record gets one row for each change, and none for a resume that changes nothing.</summary>
    [Test]
    public async Task ASessionNobodyHoldsIsComparedWithTheSettingsItsRecordKeeps()
    {
        await using var sessions = await SessionsAsync(new ManualClock());
        await using var host = await SessionHostRig.StartAsync(sessions);

        var first = await host.ConnectAsync("the client that made the session");
        var directory = Path.Combine(sessions.Root, "kept-on-disk");
        var made = Settings(headed: false, viewport: OtherViewport);

        await OpenAsync(first, directory, made);

        // No browser was up, so the session is let go when its client goes.
        await first.EndAsync();
        await WaitUntilAsync(() => host.Host.Sessions.Find(directory) is null, "the session was never let go");

        var record = (await SessionLock.ReadRecordAsync(SessionPath.For(directory)))!;

        await Assert.That(record.SettingsHistory.Count).IsEqualTo(1);
        await Assert.That(record.SettingsHistory[0].Value).IsEqualTo(Run(made).Write());

        var second = await host.ConnectAsync("a client that did not make it");
        var asked = Settings(headed: false);
        var held = await second.CallAsync(SessionToolSurface.Resume, ResumeArguments(directory, asked));

        await Assert.That((bool?)held["isError"]).IsTrue();
        await Assert.That(TextOf(held)).IsEqualTo(SessionErrors.SettingsHeldBack(
            [new SettingDifference(RunSettingNames.Viewport, $"'{OtherViewport}'", $"'{BrowserConfiguration.DefaultViewport}'", LeftOut: true)],
            Run(made),
            Run(asked),
            ResumeFinds.NotLive));

        _ = await second.CallAsync(SessionToolSurface.Resume, ResumeArguments(directory, asked));

        // A resume that changes nothing writes no row.
        var same = await second.CallAsync(SessionToolSurface.Resume, ResumeArguments(directory, asked));

        await Assert.That((bool?)same["isError"]).IsFalse();

        var after = (await SessionLock.ReadRecordAsync(SessionPath.For(directory)))!;

        await Assert.That(after.SettingsHistory.Count).IsEqualTo(2);
        await Assert.That(after.SettingsHistory[^1].Value).IsEqualTo(Run(asked).Write());
    }

    /// <summary>
    /// A hold-back promises that the same call goes through, which is not so while another BrowserAI has the
    /// session. So the guard is asked before the settings are compared.
    /// </summary>
    [Test]
    public async Task AResumeOfASessionAnotherBrowserAiHoldsIsRefusedAtOnceAndNotHeldBack()
    {
        await using var sessions = await SessionsAsync(new ManualClock());
        await using var host = await SessionHostRig.StartAsync(sessions);

        var first = await host.ConnectAsync("the client that made the session");
        var directory = Path.Combine(sessions.Root, "held-by-another-browserai");

        await OpenAsync(first, directory, Settings(headed: false, viewport: OtherViewport));

        // No browser was up, so the session is let go when its client goes.
        await first.EndAsync();
        await WaitUntilAsync(() => host.Host.Sessions.Find(directory) is null, "the session was never let go");

        // Another BrowserAI takes the session's guard, as a second install would.
        await using var held = (await SessionLock.TryAcquireAsync(
            SessionPath.For(directory),
            new SessionLockRequest { Browser = "chromium", Purpose = "the session another BrowserAI holds" },
            NullLogger.Instance)).Acquired!;

        var second = await host.ConnectAsync("a client that did not make it");
        var refused = await second.CallAsync(SessionToolSurface.Resume, ResumeArguments(directory, Settings(headed: false)));
        var text = TextOf(refused);

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(text).DoesNotContain(SettingsHoldBack.HeldBackOnce).Because(text);
        await Assert.That(text).Contains("is in use by").Because(text);
    }

    /// <summary>
    /// A change of purpose holds a closed session for a moment. A resume that comes in that moment is refused, also when
    /// the other call lets go before the resume would take the session, and the settings stay as they were.
    /// </summary>
    [Test]
    public async Task AResumeThatMeetsAHolderForAMomentOpensNothingWithOtherSettings()
    {
        Action? letGo = null;

        await using var sessions = await SessionsAsync(new ManualClock());
        await using var host = await SessionHostRig.StartAsync(sessions, environment => environment with
        {
            // The last thing an opening does before it takes the session.
            OpenSessionLog = (directory, level) =>
            {
                letGo?.Invoke();

                return environment.OpenSessionLog(directory, level);
            },
        });

        var first = await host.ConnectAsync("the client that made the session");
        var path = SessionPath.For(Path.Combine(sessions.Root, "held-for-a-moment"));
        var made = Settings(headed: false, viewport: OtherViewport);

        await OpenAsync(first, path.FullPath, made);

        // No browser was up, so the session is let go when its client goes.
        await first.EndAsync();
        await WaitUntilAsync(() => host.Host.Sessions.Find(path.FullPath) is null, "the session was never let go");

        var second = await host.ConnectAsync("a client that did not make it");

        using (var holding = LockFile.Hold(path.LockFile))
        {
            letGo = holding.Dispose;

            var refused = await second.CallAsync(SessionToolSurface.Resume, ResumeArguments(path.FullPath, Settings(headed: false)));

            await Assert.That((bool?)refused["isError"]).IsTrue().Because(TextOf(refused));
            await Assert.That(TextOf(refused)).Contains("is in use by");
        }

        await Assert.That((await SessionLock.ReadRecordAsync(path))!.SettingsHistory.Single().Value).IsEqualTo(Run(made).Write());

        // The question that a changed setting gets is still to come.
        var held = await second.CallAsync(SessionToolSurface.Resume, ResumeArguments(path.FullPath, Settings(headed: false)));

        await Assert.That(TextOf(held)).StartsWith(SettingsHoldBack.HeldBackOnce);
    }

    /// <summary>Such a record is treated as an init, because there is nothing to compare with.</summary>
    [Test]
    public async Task ASessionWhoseRecordKeepsNoSettingsIsHeldBackOnlyForALongerIdleTime()
    {
        await using var rig = await SessionsAsync(new ManualClock());
        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var older = await LegacySessionAsync(rig, "written-before-settings");
        var longer = await LegacySessionAsync(rig, "written-before-settings-longer");

        var window = await CallAsync(harness, SessionToolSurface.Resume, ResumeArguments(older.FullPath, Settings(headed: true, transcript: true, idle: 60, viewport: OtherViewport)));

        await Assert.That((bool?)window["isError"]).IsFalse()
            .Because("a session with no recorded settings was held back for a difference it cannot know of");

        var asked = Settings(headed: false, idle: 240);
        var held = await CallAsync(harness, SessionToolSurface.Resume, ResumeArguments(longer.FullPath, asked));

        await Assert.That((bool?)held["isError"]).IsTrue();
        await Assert.That(TextOf(held)).IsEqualTo(SessionErrors.LongerIdleHeldBack(Run(asked)));

        var through = await CallAsync(harness, SessionToolSurface.Resume, ResumeArguments(longer.FullPath, asked));

        await Assert.That((bool?)through["isError"]).IsFalse();
    }

    [Test]
    public async Task ALongerIdleTimeTheLastRunAlreadyHadGoesThroughWithNoWarning()
    {
        await using var rig = await SessionsAsync(new ManualClock());
        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var directory = Path.Combine(rig.Root, "kept-longer");
        var longer = Settings(headed: false, idle: 240);

        _ = await CallAsync(harness, SessionToolSurface.Init, InitArguments(directory, longer));
        await OpenAsync(harness, directory, longer);

        var repeated = await CallAsync(harness, SessionToolSurface.Resume, ResumeArguments(directory, longer));

        await Assert.That((bool?)repeated["isError"]).IsFalse()
            .Because("a longer time identical to the last run was held back again");
        await Assert.That(TextOf(repeated)).DoesNotContain("Updates wait");

        var never = Settings(headed: false, idle: IdleSetting.NeverWord);
        var held = await CallAsync(harness, SessionToolSurface.Resume, ResumeArguments(directory, never));

        await Assert.That((bool?)held["isError"]).IsTrue();
        await Assert.That(TextOf(held)).Contains(SettingsHoldBack.UpdatesWait(Run(never)));

        // A visible window's hour, kept for a browser without a window, is longer than usual there.
        var visible = Path.Combine(rig.Root, "visible-hour");

        await OpenAsync(harness, visible, Settings(headed: true, idle: 60));

        var hiddenHour = Settings(headed: false, idle: 60);
        var switched = await CallAsync(harness, SessionToolSurface.Resume, ResumeArguments(visible, hiddenHour));

        await Assert.That((bool?)switched["isError"]).IsTrue();
        await Assert.That(TextOf(switched)).Contains(
            "Updates wait while this browser is open. BrowserAI installs an update on its own only once every session's browser has closed; a browser with no window closes after 10 minutes by default, and this one after 60 minutes in which no call names the session");
    }

    [Test]
    public async Task EveryAnswerThatOpensAVisibleWindowEndsWithTheHintAndNoOtherDoes()
    {
        await using var rig = await SessionsAsync(new ManualClock());
        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var visible = Path.Combine(rig.Root, "with-a-window");
        var hidden = Path.Combine(rig.Root, "without-a-window");

        var opened = TextOf(await CallAsync(harness, SessionToolSurface.Init, InitArguments(visible, Settings(headed: true, idle: 60))));
        var openedHidden = TextOf(await CallAsync(harness, SessionToolSurface.Init, InitArguments(hidden, Settings(headed: false))));
        var alreadyLive = TextOf(await CallAsync(harness, SessionToolSurface.Resume, ResumeArguments(visible, Settings(headed: true, idle: 60))));

        await Assert.That(opened.TrimEnd('\n')).EndsWith("\nWhen the part that needs the person is done, resume with headed: false. The browser closes and opens again without a window, and a clean close keeps its logins, cookies, storage, tabs and history.");
        await Assert.That(openedHidden).DoesNotContain(SettingsHoldBack.HeadedHint);
        await Assert.That(alreadyLive).StartsWith(SessionAnswers.AlreadyLive(browserUp: false, purposeChanged: false));
        await Assert.That(alreadyLive).DoesNotContain(SettingsHoldBack.HeadedHint)
            .Because("an answer that opened no window carried the line");
    }

    [Test]
    public async Task TheSchemasRequireTheFourAndTheWindowsDescriptionSaysWhatItCostsAndWhatSwitchingKeeps()
    {
        await using var rig = await SessionsAsync(new ManualClock());
        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var listed = await harness.Client.RoundTripAsync("tools/list");
        var tools = (listed["tools"]?.AsArray() ?? []).OfType<JsonObject>().ToDictionary(tool => (string)tool["name"]!, StringComparer.Ordinal);

        foreach (var name in new[] { SessionToolSurface.Init, SessionToolSurface.Resume })
        {
            var schema = tools[name]["inputSchema"]!;
            var required = (schema["required"]?.AsArray() ?? []).Select(entry => (string?)entry).ToList();

            foreach (var stated in RunSettingNames.Stated)
            {
                await Assert.That(required).Contains(stated)
                    .Because($"{name} does not require '{stated}'");
            }

            var headed = (string)schema["properties"]![RunSettingNames.Headed]!["description"]!;

            await Assert.That(headed).Contains("A visible window takes the person's screen and focus: Chromium's comes to the front and takes the keyboard focus when it opens, and Firefox's may, and like any open browser it holds BrowserAI's automatic updates back until it closes or the person chooses Install now, which closes it.");
            await Assert.That(headed).Contains("Switching between visible and hidden closes the browser and opens it again, and a clean close keeps logins, cookies, storage, tabs and history");

            var idle = (string)schema["properties"]![IdleSetting.ParameterName]!["description"]!;

            await Assert.That(idle).Contains("The usual values are 10 minutes without a window and 60 with one.");
            await Assert.That(idle).Contains("unless the person chooses Install now, which closes it.");
            await Assert.That(idle).Contains("A call that sets a longer time is held back once with a warning, unless it is a resume that repeats its last run's time and mode.");

            // No description may be longer than what a client hands to a model.
            foreach (var description in new[] { (string)tools[name]["description"]! }
                .Concat((schema["properties"]?.AsObject() ?? []).Select(property => (string)property.Value!["description"]!)))
            {
                await Assert.That(description.Length).IsLessThanOrEqualTo(ClientTruncationBudget.Characters)
                    .Because($"a description on {name} is past the client's budget");
            }
        }
    }

    /// <summary>
    /// The answer that opens the window ends with a longer hint of its own, so the reminder comes only after it.
    /// </summary>
    [Test]
    public async Task EveryAnswerWhileTheWindowIsUpEndsWithTheReminderAndNoOtherDoes()
    {
        await using var rig = await SessionsAsync(new ManualClock());
        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var visible = Path.Combine(rig.Root, "window-up");
        var hidden = Path.Combine(rig.Root, "no-window");

        var opened = await CallAsync(harness, SessionToolSurface.Init, InitArguments(visible, Settings(headed: true)));

        await OpenAsync(harness, hidden, Settings(headed: false));

        await Assert.That(TextOf(opened)).DoesNotContain(VisibleWindowReminder.Text)
            .Because("the answer that opens the window ends with the longer hint");

        var beforeTheBrowser = await CallAsync(harness, SessionToolSurface.CatchUp, CatchUpArguments(visible));

        await Assert.That(TextOf(beforeTheBrowser)).DoesNotContain(VisibleWindowReminder.Text)
            .Because("no window is up before the first browser call");

        var plain = await NavigateAsync(harness, hidden, "a page in a session without a window");
        var navigated = await NavigateAsync(harness, visible, "a page in the visible window");

        // A block of its own, behind the ones that a hidden session gets.
        await Assert.That(navigated["content"]!.AsArray().Count).IsEqualTo(plain["content"]!.AsArray().Count + 1);
        await Assert.That(TextOf(navigated)).IsEqualTo(TextOf(plain) + VisibleWindowReminder.Text);
        await Assert.That(TextOf(plain)).DoesNotContain(VisibleWindowReminder.Text);

        var refused = await CallAsync(harness, "browser_navigate", new JsonObject { ["session"] = visible, ["url"] = "data:text/html,<h1>ok</h1>" });

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(TextOf(refused)).IsEqualTo(SessionErrors.WhyMissing("browser_navigate") + VisibleWindowReminder.Text);

        var ofOurOwn = await CallAsync(harness, SessionToolSurface.CatchUp, CatchUpArguments(visible));
        var alreadyLive = await CallAsync(harness, SessionToolSurface.Resume, ResumeArguments(visible, Settings(headed: true)));

        await Assert.That(TextOf(ofOurOwn)).EndsWith(VisibleWindowReminder.Text);
        await Assert.That(TextOf(alreadyLive)).EndsWith(VisibleWindowReminder.Text);

        // The session's record keeps the answers without the reminder.
        await Assert.That(TextOf(await CallAsync(harness, SessionToolSurface.CatchUp, CatchUpArguments(visible)))[..^VisibleWindowReminder.Text.Length])
            .DoesNotContain(VisibleWindowReminder.Text);

        var closed = await CallAsync(harness, SessionToolSurface.Close, new JsonObject { ["session"] = visible, ["why"] = "the suite closing the window" });
        var afterwards = await NavigateAsync(harness, visible, "a call after the window has gone");

        await Assert.That(TextOf(closed)).DoesNotContain(VisibleWindowReminder.Text);
        await Assert.That(TextOf(afterwards)).DoesNotContain(VisibleWindowReminder.Text)
            .Because("the window has gone and the answer still says it is there");
    }

    /// <summary>
    /// The reminder is written into the bytes of the child's answer. Parsing the answer and writing it again would
    /// change its escapes and spaces.
    /// </summary>
    [Test]
    public async Task TheReminderStandsBehindTheContentAndTheChildsBytesStayTheChilds()
    {
        const string Block = $$"""{"type":"text","text":"{{VisibleWindowReminder.Text}}"}""";
        const string Escaped = "\\u00e9 \\/ ]} \\\"content\\\": [";

        (string Before, string After)[] answers =
        [
            ($$"""{ "content" : [ {"type":"text","text":"{{Escaped}}"} ] , "isError":false}""", $$"""{ "content" : [ {"type":"text","text":"{{Escaped}}"} ,{{Block}}] , "isError":false}"""),
            ("""{"content":[]}""", $$"""{"content":[{{Block}}]}"""),
            ("""{"content":[ ]}""", $$"""{"content":[ {{Block}}]}"""),
            ("""{"_meta":{"content":[1.50]},"content":[{"content":[2]}]}""", $$"""{"_meta":{"content":[1.50]},"content":[{"content":[2]},{{Block}}]}"""),
        ];

        foreach (var (before, after) in answers)
        {
            var with = VisibleWindowReminder.After(Encoding.UTF8.GetBytes(before));

            await Assert.That(with).IsNotNull().Because(before);
            await Assert.That(Encoding.UTF8.GetString(with!)).IsEqualTo(after);
            await Assert.That(TextOf(JsonNode.Parse(with!)!.AsObject())).EndsWith(VisibleWindowReminder.Text);
        }

        foreach (var without in new[] { "{}", "[]", "3", """{"content":"text"}""", """{"content":[],"content":null}""", """{"other":[{"content":[]}]}""", "{\"content\":[" })
        {
            await Assert.That(VisibleWindowReminder.After(Encoding.UTF8.GetBytes(without))).IsNull().Because(without);
        }
    }

    /// <summary>
    /// The reminder on every answer asks for exactly this call, so it must not be held back.
    /// </summary>
    [Test]
    public async Task AResumeThatOnlyHidesTheWindowGoesThroughAtOnce()
    {
        await using var rig = await SessionsAsync(new ManualClock());
        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        var live = Path.Combine(rig.Root, "hidden-again");

        await OpenAsync(harness, live, Settings(headed: true));
        _ = await NavigateAsync(harness, live, "the call that starts the browser");

        // With another change beside it, or an idle time that makes updates wait longer, it is held back.
        foreach (var more in new[] { Settings(headed: false, transcript: true), Settings(headed: false, viewport: OtherViewport), Settings(headed: false, idle: 240) })
        {
            var held = await CallAsync(harness, SessionToolSurface.Resume, ResumeArguments(live, more));

            await Assert.That((bool?)held["isError"]).IsTrue();
            await Assert.That(TextOf(held)).StartsWith(SettingsHoldBack.HeldBackOnce);
        }

        var withAWindow = rig.SessionChildren[^1];
        var switched = await CallAsync(harness, SessionToolSurface.Resume, ResumeArguments(live, Settings(headed: false)));

        await Assert.That((bool?)switched["isError"]).IsFalse()
            .Because("the call the reminder asks for was refused");
        await Assert.That(withAWindow.ToolCallsReceived).Contains(LiveSession.BrowserCloseTool);
        await Assert.That((bool?)(await ConfigOfAsync(rig.Launches[^1]))["browser"]?["launchOptions"]?["headless"]).IsTrue();
        await Assert.That(TextOf(await NavigateAsync(harness, live, "a page without a window"))).DoesNotContain(VisibleWindowReminder.Text);

        // The same after a close, by what the record says of the last run.
        var closed = Path.Combine(rig.Root, "closed-first");

        await OpenAsync(harness, closed, Settings(headed: true));
        _ = await NavigateAsync(harness, closed, "the call that starts the browser");
        _ = await CallAsync(harness, SessionToolSurface.Close, new JsonObject { ["session"] = closed, ["why"] = "the suite closing the window" });

        await Assert.That((bool?)(await CallAsync(harness, SessionToolSurface.Resume, ResumeArguments(closed, Settings(headed: false))))["isError"]).IsFalse();

        // The other way round puts a window on the person's screen, so it is held back.
        await Assert.That((bool?)(await CallAsync(harness, SessionToolSurface.Resume, ResumeArguments(live, Settings(headed: true))))["isError"]).IsTrue();
    }

    /// <summary>A value that does not have all the settings reads back as nothing.</summary>
    [Test]
    public async Task AStoredRunReadsBackAsTheSameSettingsAndAnUnreadableOneAsNothing()
    {
        var full = new SessionRunSettings(
            Headed: true,
            Transcript: true,
            Debug: true,
            new RunOptions { Viewport = new ViewportSize(1280, 720), Locale = "de-CH", TimeZone = null, IgnoreHttpsErrors = true, CaptureNetwork = true },
            IdleSetting.Never);
        var plain = new SessionRunSettings(false, false, false, RunOptions.Default, IdleSetting.Of(10));

        await Assert.That(SessionRunSettings.Read(full.Write())).IsEqualTo(full);
        await Assert.That(SessionRunSettings.Read(plain.Write())).IsEqualTo(plain);

        var partial = JsonNode.Parse(plain.Write())!.AsObject();

        _ = partial.Remove(RunSettingNames.Locale);

        await Assert.That(SessionRunSettings.Read(partial.ToJsonString())).IsNull();
        await Assert.That(SessionRunSettings.Read("not json")).IsNull();
        await Assert.That(SessionRunSettings.Read("[]")).IsNull();
    }

    /// <summary>
    /// One setting of another kind makes the whole run unreadable, also the time zone and the device, which may be
    /// missing or null. A name twice and half of a surrogate pair throw; no BrowserAI has written either.
    /// </summary>
    [Test]
    [Arguments("headed", "\"true\"", "(none)")]
    [Arguments("headed", "1", "(none)")]
    [Arguments("headed", "null", "(none)")]
    [Arguments("debug", "0", "(none)")]
    [Arguments("locale", "7", "(none)")]
    [Arguments("locale", "\"\\ud83d\"", "(none)")]
    [Arguments("locale", "\"en-GB\",\"locale\":\"en-US\"", "(none)")]
    [Arguments("viewport", "[1280,720]", "(none)")]
    [Arguments("viewport", "\"wide\"", "(none)")]
    [Arguments("timezone", "null", "null null 10")]
    [Arguments("timezone", "\"Europe/Paris\"", "Europe/Paris null 10")]
    [Arguments("timezone", "7", "(none)")]
    [Arguments("timezone", "{}", "(none)")]
    [Arguments("timezone", "\"\\ud83d\"", "(none)")]
    [Arguments("timezone", "{},\"device\":\"\\ud83d\"", "(none)")]
    [Arguments("timezone", "\"\\ud83d\",\"device\":7", "(none)")]
    [Arguments("device", "null", "null null 10")]
    [Arguments("device", "\"Pixel 7\"", "null Pixel 7 10")]
    [Arguments("device", "true", "(none)")]
    [Arguments("device", "[]", "(none)")]
    [Arguments("idleMinutes", "0", "(none)")]
    [Arguments("idleMinutes", "\"never\"", "null null null")]
    [Arguments("idleMinutes", "\"10\"", "(none)")]
    [Arguments("idleMinutes", "10.5", "(none)")]
    [Arguments("idleMinutes", "5000000000", "(none)")]
    [Arguments("idleMinutes", "null", "(none)")]
    public async Task ASettingOfAnotherKindMakesAStoredRunUnreadable(string setting, string written, string reads)
    {
        var plain = JsonNode.Parse(new SessionRunSettings(false, false, false, RunOptions.Default with { TimeZone = null }, IdleSetting.Of(10)).Write())!.AsObject();

        _ = plain.Remove(setting);

        var stored = plain.ToJsonString()[..^1] + $",\"{setting}\":{written}}}";

        await Assert.That(await Json.ReadingAsync(() => SessionRunSettings.Read(stored) is { } run
            ? $"{run.Run.TimeZone ?? "null"} {run.Run.Device ?? "null"} {run.Idle.Minutes?.ToString(CultureInfo.InvariantCulture) ?? "null"}"
            : null)).IsEqualTo(reads).Because(stored);
    }

    /// <summary>The settings that a test asks for, as the call writes them.</summary>
    private sealed record AskedSettings(bool Headed, bool Transcript, bool CaptureNetwork, JsonNode Idle, string? Viewport, string? Locale);

    private static AskedSettings Settings(bool headed, bool transcript = false, bool captureNetwork = false, JsonNode? idle = null, string? viewport = null, string? locale = null) =>
        new(headed, transcript, captureNetwork, idle ?? (headed ? 60 : 10), viewport, locale);

    /// <summary>What the product makes of a test's settings, with every one that was left out at its default.</summary>
    private static SessionRunSettings Run(AskedSettings asked) =>
        new(
            asked.Headed,
            asked.Transcript,
            Debug: false,
            new RunOptions
            {
                Viewport = asked.Viewport is { } viewport && ViewportSize.TryParse(viewport, out var size) ? size : BrowserConfiguration.DefaultViewport,
                Locale = asked.Locale ?? BrowserConfiguration.HostLocale,
                TimeZone = BrowserConfiguration.HostTimeZone,
                CaptureNetwork = asked.CaptureNetwork,
            },
            asked.Idle.GetValueKind() is System.Text.Json.JsonValueKind.String ? IdleSetting.Never : IdleSetting.Of((int)asked.Idle));

    private static JsonObject InitArguments(string directory, AskedSettings asked) =>
        WithSettings(new JsonObject { ["directory"] = directory, ["purpose"] = "a session whose settings the suite changes" }, asked);

    private static JsonObject ResumeArguments(string directory, AskedSettings asked) =>
        WithSettings(new JsonObject { ["directory"] = directory, ["why"] = "the suite resuming with other settings" }, asked);

    private static JsonObject WithSettings(JsonObject arguments, AskedSettings asked)
    {
        arguments[RunSettingNames.Headed] = asked.Headed;
        arguments[RunSettingNames.Transcript] = asked.Transcript;
        arguments[RunSettingNames.CaptureNetwork] = asked.CaptureNetwork;
        arguments[IdleSetting.ParameterName] = asked.Idle.DeepClone();

        if (asked.Viewport is { } viewport)
        {
            arguments[RunSettingNames.Viewport] = viewport;
        }

        if (asked.Locale is { } locale)
        {
            arguments[RunSettingNames.Locale] = locale;
        }

        return arguments;
    }

    private static JsonObject CatchUpArguments(string directory) =>
        new() { ["session"] = directory, ["why"] = "the suite reading the session back" };

    private static async Task OpenAsync(McpTestHarness harness, string directory, AskedSettings asked)
    {
        var answer = await CallAsync(harness, SessionToolSurface.Init, InitArguments(directory, asked));

        if ((bool?)answer["isError"] is true)
        {
            throw new InvalidOperationException($"The arm could not open '{directory}': {TextOf(answer)}");
        }
    }

    private static async Task OpenAsync(HostConnection connection, string directory, AskedSettings asked)
    {
        var answer = await connection.CallAsync(SessionToolSurface.Init, InitArguments(directory, asked));

        if ((bool?)answer["isError"] is true)
        {
            throw new InvalidOperationException($"The arm could not open '{directory}': {TextOf(answer)}");
        }
    }

    /// <summary>A session whose record keeps no settings, as older builds wrote it.</summary>
    private static async Task<SessionPath> LegacySessionAsync(RigSessionEnvironment rig, string name)
    {
        var path = SessionPath.For(Path.Combine(rig.Root, name));

        SessionFolders.Create(path);

        await using ((await SessionLock.TryAcquireAsync(path, new SessionLockRequest { Browser = SessionManager.DefaultBrowser, Purpose = "a session from before settings were kept" }, NullLogger.Instance)).Acquired!)
        {
        }

        return path;
    }

    private static JsonObject NavigateArguments(string directory, string why) => new()
    {
        ["session"] = directory,
        ["why"] = why,
        ["url"] = "data:text/html,<h1>ok</h1>",
    };

    private static async Task<JsonObject> ConfigOfAsync(BrowserAI.Protocol.ChildProcessOptions launch)
    {
        var file = launch.Arguments[launch.Arguments.ToList().IndexOf("--config") + 1];

        return JsonNode.Parse(await File.ReadAllTextAsync(file))!.AsObject();
    }

    private static async Task<RigSessionEnvironment> SessionsAsync(ManualClock clock) =>
        await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour();
                child.Tools["browser_snapshot"] = new FakeToolBehaviour();
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
            },
            opensDefaultSession: false,
            browserIdlePeriod: ShortPeriod,
            clock: clock);
}
