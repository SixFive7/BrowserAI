// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Page;
using BrowserAI.Registration;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// The person's switch for code of an agent's own: off until a click on BrowserAI's page, read for each call, and
/// out of reach of an agent that has only BrowserAI.
/// </summary>
/// <remarks>
/// The switch is one file in the data root. Every test has a data root of its own, and where the page and a
/// session are both in a test they share it, as they do in the background.
/// </remarks>
internal sealed class OwnCodeSwitchTests
{
    private const string Tool = "browser_run_code_unsafe";

    private const string Answer = "the double's answer to the script";

    private const string SwitchOn = """{"action":"own-code","on":"true"}""";

    private const string SwitchOff = """{"action":"own-code","on":"false"}""";

    /// <summary>What a call is told while the switch is off and nothing is wrong with its file.</summary>
    private static string Off => SessionErrors.ToolIsSwitchedOff(Tool, RepositoryVerdicts.Committed.Find(Tool)!.Switch!.Instead, unread: null);

    /// <summary>
    /// A new install refuses the tool and still lists it. One click lets it through in the sessions that are open,
    /// and one click refuses it again there.
    /// </summary>
    [Test]
    public async Task TheToolIsRefusedUntilAClickOnThePageAndAgainAfterTheNext()
    {
        await using var sessions = await SessionsAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);
        await using var page = await PageOverAsync(sessions);

        var other = await OpenAsync(rig, sessions, "other");
        var address = await page.HandOutAsync(PageKind.Setup);

        await Assert.That((await rig.ListedToolsAsync()).Find(Tool)).IsNotNull();
        await Assert.That((await PageRig.GetAsync(address)).Body).Contains(SwitchAt(on: false));

        await refusedAsync();

        await clickAsync(SwitchOn, on: true, "Agents may run their own code on this PC now, in every open session too.");

        foreach (var session in new[] { rig.Session!, other })
        {
            var ran = await CallAsync(rig, session);

            await Assert.That((bool?)ran["isError"]).IsNotEqualTo(true).Because(TextOf(ran));
            await Assert.That(TextOf(ran)).Contains(Answer);
        }

        await clickAsync(SwitchOff, on: false, "Agents may not run their own code on this PC any more, in no open session either. Code that runs already goes on to its end.");

        await refusedAsync();

        async Task refusedAsync()
        {
            foreach (var session in new[] { rig.Session!, other })
            {
                var before = Received(sessions);
                var refused = await CallAsync(rig, session);

                await Assert.That((bool?)refused["isError"]).IsTrue();
                await Assert.That(TextOf(refused)).IsEqualTo(Off);
                await Assert.That(Received(sessions)).IsEqualTo(before);

                // In the session's log like every refusal, with the reason the caller gave.
                var row = (await RecordedSession.LogOfAsync(session))[^1];

                await Assert.That(row.Tool).IsEqualTo(Tool);
                await Assert.That(row.Why).IsEqualTo(Why);
                await Assert.That(row.Outcome).IsEqualTo(SessionStore.Failed);
                await Assert.That(row.Failure).IsEqualTo(Off);
            }
        }

        async Task clickAsync(string body, bool on, string said)
        {
            using var stream = await page.StreamAsync(address, 1, "setup");

            await Assert.That((await page.ActAsync(body)).Status).IsEqualTo(204);

            var html = await StateContainingAsync(stream, said);

            await Assert.That(html).IsNotNull();
            await Assert.That(html!).Contains(SwitchAt(on));
            await LetGoOfAsync(sessions.OwnCode.Where);
        }
    }

    /// <summary>
    /// The refusal names the switch as the page writes it and says that the person decides. It names tools that this
    /// BrowserAI has, and it is short.
    /// </summary>
    [Test]
    public async Task TheRefusalSendsThePersonToTheSwitchThatThePageHas()
    {
        await using var page = await PageRig.CreateAsync();

        var shown = (await PageRig.GetAsync(await page.HandOutAsync(PageKind.Setup))).Body;

        await Assert.That(Off).Contains($"'{OwnCodeContent.Label}'").And.Contains($"'{PageContent.AppsTitle}'").And.Contains("Only the person at this computer decides", StringComparison.OrdinalIgnoreCase);
        await Assert.That(shown).Contains($"<span class=\"switch-label\">{PageContent.Text(OwnCodeContent.Label)}</span>");
        await Assert.That(shown).Contains($">{PageContent.AppsTitle}</h1>");

        // The page names the one tool that waits for the switch, and the refusal one that does the work without it.
        await Assert.That(RepositoryVerdicts.Committed.Upstream.Where(static row => row.Switch is not null).Select(static row => row.Name)).IsEquivalentTo((string[])[Tool]);
        await Assert.That(OwnCodeContent.Allows).Contains(Tool);
        await Assert.That(Off).Contains("browser_evaluate");
        await Assert.That(RepositoryVerdicts.Committed.Find("browser_evaluate")!.Switch).IsNull();
        await Assert.That(Off.Length).IsLessThan(600);
    }

    /// <summary>A switch that cannot be read counts as off, and both the caller and the page are told why.</summary>
    [Test]
    [Arguments("damaged")]
    [Arguments("empty")]
    [Arguments("held")]
    [Arguments("a folder")]
    public async Task ASwitchThatCannotBeReadIsOffAndSaysWhy(string how)
    {
        await using var sessions = await SessionsAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);
        await using var page = await PageOverAsync(sessions);

        var file = sessions.OwnCode.Where;

        // On before it breaks, so that a remembered answer would let the call through.
        await SwitchAsync(sessions.OwnCode, on: true);

        var before = await CallAsync(rig, rig.Session!);

        await Assert.That((bool?)before["isError"]).IsNotEqualTo(true).Because(TextOf(before));

        await using (var holder = how is "held" ? await TestFiles.OpenAloneAsync(file, FileAccess.ReadWrite) : null)
        {
            switch (how)
            {
                case "damaged":
                    await File.WriteAllTextAsync(file, "onn\0\0");
                    break;

                case "empty":
                    await File.WriteAllTextAsync(file, string.Empty);
                    break;

                case "a folder":
                    File.Delete(file);
                    _ = Directory.CreateDirectory(file);
                    break;
            }

            if (how is "damaged" or "empty")
            {
                await LetGoOfAsync(file);
            }

            var read = await sessions.OwnCode.ReadAsync();
            var refused = TextOf(await CallAsync(rig, rig.Session!));

            await Assert.That(read.On).IsFalse();
            await Assert.That(read.Unread).IsNotNull().And.Contains(file);
            await Assert.That(refused).IsEqualTo(SessionErrors.ToolIsSwitchedOff(Tool, RepositoryVerdicts.Committed.Find(Tool)!.Switch!.Instead, read.Unread));
            await Assert.That(refused).StartsWith(Off).And.Contains(read.Unread!);

            var shown = (await PageRig.GetAsync(await page.HandOutAsync(PageKind.Setup))).Body;

            await Assert.That(shown).Contains(SwitchAt(on: false)).And.Contains("BrowserAI could not read this switch, so it counts as off.").And.Contains(PageContent.Text(read.Unread!));
        }

        if (how is "a folder")
        {
            return;
        }

        // A click writes it anew over whatever was there.
        await Assert.That((await page.ActAsync(SwitchOn)).Status).IsEqualTo(204);
        await Assert.That(await WaitForAsync(async () => (await sessions.OwnCode.ReadAsync()).On)).IsTrue();
        await LetGoOfAsync(file);

        var after = await CallAsync(rig, rig.Session!);

        await Assert.That((bool?)after["isError"]).IsNotEqualTo(true).Because(TextOf(after));
    }

    /// <summary>
    /// A switch that is on stays on while another program has its file for a moment. A virus scanner does that, and a
    /// call would be refused then as if the person had not switched it on.
    /// </summary>
    [Test]
    [Arguments("held")]
    [Arguments("refused")]
    public async Task ASwitchThatIsHeldForAMomentIsReadOnceItIsLetGo(string how)
    {
        using var scratch = await ScratchDirectory.CreateAsync("own-code-held");

        var setting = OwnCodeSwitch.In(scratch.Path);

        await SwitchAsync(setting, on: true);

        // The read's patience cannot run out before the file is let go, because this clock stands still until then.
        var clock = new ManualClock();
        Task<OwnCodeReading> read;

        if (how is "held")
        {
            // For reading, because a virus scanner looks at a file that was open for writing once more.
            await using (await TestFiles.OpenAloneAsync(setting.Where, FileAccess.Read))
            {
                // The first try is made before this returns, so it has met the holder.
                read = setting.ReadAsync(clock);
            }
        }
        else
        {
            var file = new FileInfo(setting.Where);
            var nobodyReads = new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null), FileSystemRights.ReadData, AccessControlType.Deny);
            var rights = file.GetAccessControl();

            rights.AddAccessRule(nobodyReads);
            file.SetAccessControl(rights);

            read = setting.ReadAsync(clock);

            _ = rights.RemoveAccessRule(nobodyReads);
            file.SetAccessControl(rights);
        }

        await clock.AdvanceUntilAsync(read, TimeSpan.FromMilliseconds(SessionTimes.RenameRetryLongestDelayMilliseconds));
        await Assert.That(await read).IsEqualTo(new OwnCodeReading(On: true, Unread: null));
    }

    /// <summary>A click that cannot write the switch says so, with what counts now, and the page goes on.</summary>
    [Test]
    public async Task AClickThatCannotBeWrittenSaysHowTheSwitchIs()
    {
        await using var page = await PageRig.CreateAsync();

        var address = await page.HandOutAsync(PageKind.Setup);
        var setting = OwnCodeSwitch.In(page.Facts.DataRoot);

        await SwitchAsync(setting, on: true);

        using var stream = await page.StreamAsync(address, 1, "setup");

        // Another program reads the file and lets nobody replace it, so the switch stays on.
        await using (var reader = new FileStream(setting.Where, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous))
        {
            await Assert.That((await page.ActAsync(SwitchOff)).Status).IsEqualTo(204);

            var html = await StateContainingAsync(stream, "BrowserAI could not switch that off. It is on.");

            await Assert.That(html).IsNotNull();
            await Assert.That(html!).Contains(SwitchAt(on: true));
        }

        await Assert.That((await page.ActAsync(SwitchOff)).Status).IsEqualTo(204);
        await Assert.That(await StateContainingAsync(stream, "Agents may not run their own code on this PC any more")).IsNotNull();
        await Assert.That((await setting.ReadAsync()).On).IsFalse();

        // Neither state, and no state at all, are refused like an unknown action.
        await Assert.That((await page.ActAsync("""{"action":"own-code","on":"maybe"}""")).Status).IsEqualTo(404);
        await Assert.That((await page.ActAsync("""{"action":"own-code"}""")).Status).IsEqualTo(404);
    }

    /// <summary>
    /// A background that stops right after a click on the switch waits until that click is written, for as long as the write
    /// itself tries. The stop of the page does not wait for it, because the sessions close after that.
    /// </summary>
    [Test]
    public async Task ABackgroundThatStopsWaitsForTheClickOnTheSwitch()
    {
        await using var page = await PageRig.CreateAsync();

        _ = await page.HandOutAsync(PageKind.Setup);

        var setting = OwnCodeSwitch.In(page.Facts.DataRoot);

        await SwitchAsync(setting, on: true);

        await using (new FileStream(setting.Where, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous))
        {
            await Assert.That((await page.ActAsync(SwitchOff)).Status).IsEqualTo(204);

            await page.Page.DisposeAsync().AsTask().WaitAsync(TestDefaults.InProcessHang);
            page.Clock.Advance(ProcessBounds.PageSwitchStopBound - TimeSpan.FromTicks(ManualClock.OneTick));

            await Assert.That(page.Page.SwitchWritten.IsCompleted).IsFalse().Because("the background would end before the click is written, and the next one would start with the old word");
        }

        await page.Page.SwitchWritten.WaitAsync(TestDefaults.InProcessHang);
        await Assert.That((await setting.ReadAsync()).On).IsFalse();
    }

    /// <summary>A program that keeps the switch's file open keeps no background from ending, and that end fits every wait for it.</summary>
    [Test]
    public async Task ABackgroundThatStopsWaitsForTheClickNoLongerThanItsBound()
    {
        await using var page = await PageRig.CreateAsync();

        _ = await page.HandOutAsync(PageKind.Setup);

        var setting = OwnCodeSwitch.In(page.Facts.DataRoot);

        await SwitchAsync(setting, on: true);

        await using (new FileStream(setting.Where, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous))
        {
            await Assert.That((await page.ActAsync(SwitchOff)).Status).IsEqualTo(204);

            await page.Page.DisposeAsync().AsTask().WaitAsync(TestDefaults.InProcessHang);
            page.Clock.Advance(ProcessBounds.PageSwitchStopBound);
            await page.Page.SwitchWritten.WaitAsync(TestDefaults.InProcessHang);
        }

        await Assert.That(ProcessBounds.PageSwitchStopBound).IsGreaterThan(SessionTimes.RenameBudget).Because("the write tries for so long");
        await Assert.That(ProcessBounds.PageListenerStopBound + ProcessBounds.PageSwitchStopBound).IsLessThan(ProcessBounds.BackgroundStopBound);

        // Only a run of the whole program shows the wait at its place, so its line is looked for: behind the close of the sessions.
        var program = await File.ReadAllTextAsync(Path.Combine(RepositoryLayout.Root.FullName, "src", "BrowserAI", "Program.Background.cs"));
        var closed = program.IndexOf("await ending.EverySessionIsClosedAsync(", StringComparison.Ordinal);

        await Assert.That(closed).IsGreaterThan(0);
        await Assert.That(program.IndexOf("await (verbs.Page?.SwitchWritten ?? Task.CompletedTask)", StringComparison.Ordinal)).IsGreaterThan(closed);
    }

    /// <summary>
    /// The button above the cards reads the switch again as well as the apps, because the time beside it is said of both.
    /// What a click on the switch came to goes then: it could say the opposite of the switch below it.
    /// </summary>
    [Test]
    public async Task ReadAgainShowsTheSwitchAsItIsNow()
    {
        const string Allowed = "Agents may run their own code on this PC now";

        await using var page = await PageRig.CreateAsync();

        var setting = OwnCodeSwitch.In(page.Facts.DataRoot);

        using var stream = await page.StreamAsync(await page.HandOutAsync(PageKind.Setup), 1, "setup");

        await Assert.That((await page.ActAsync(SwitchOn)).Status).IsEqualTo(204);
        await Assert.That(await PageBoardTests.StateContainingAsync(stream, Allowed)).Contains(SwitchAt(on: true));

        // A person resets the switch by deleting its file.
        await LetGoOfAsync(setting.Where);
        File.Delete(setting.Where);

        await Assert.That((await page.ActAsync("""{"action":"read-registration"}""")).Status).IsEqualTo(204);

        var read = await PageBoardTests.StateContainingAsync(stream, SwitchAt(on: false));

        await Assert.That(read).IsNotNull();
        await Assert.That(read!).DoesNotContain(Allowed);
    }

    /// <summary>
    /// A data root that an older version used has its settings and no such switch, so an update leaves the tool off.
    /// The approval for every tool in the apps does not switch it on.
    /// </summary>
    [Test]
    public async Task AnOlderVersionsSettingsLeaveItOff()
    {
        await using var sessions = await SessionsAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var settings = RegistrationSettingsFile.In(sessions.Environment.Paths.RootAppDir);

        await File.WriteAllTextAsync(settings.Where, "{\n  \"schemaVersion\": 1,\n  \"setUpIn\": {\n    \"codex\": true\n  },\n  \"toolsWithoutAsking\": \"on\"\n}\n");
        await LetGoOfAsync(settings.Where);

        await Assert.That((await settings.ReadAsync()).Settings!.ToolsWithoutAsking).IsEqualTo(ToolsWithoutAsking.On);
        await Assert.That(TextOf(await CallAsync(rig, rig.Session!))).IsEqualTo(Off);

        // The older version writes its own settings again without touching the switch, and the other way round.
        await SwitchAsync(sessions.OwnCode, on: true);
        await settings.WriteAsync(RegistrationSettings.Defaults);
        await LetGoOfAsync(settings.Where);

        await Assert.That((await sessions.OwnCode.ReadAsync()).On).IsTrue();
        await Assert.That((await settings.ReadAsync()).Settings).IsEqualTo(RegistrationSettings.Defaults);
    }

    /// <summary>
    /// The refusal stands where a tool's verdict is given: behind what is wrong with the call's session and
    /// arguments, and before what the session's browser and the missing reason are refused for.
    /// </summary>
    [Test]
    public async Task TheRefusalStandsWhereAToolsVerdictIsGiven()
    {
        await using var sessions = await SessionsAsync();
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var absent = Path.Combine(sessions.Root, "never-a-session");

        await Assert.That(await saidAsync(new JsonObject { ["code"] = "x", ["session"] = rig.Session!, ["why"] = Why, ["speed"] = 3 })).Contains("'speed'").And.DoesNotContain("switched off");
        await Assert.That(await saidAsync(new JsonObject { ["code"] = "x", ["why"] = Why })).IsEqualTo(SessionErrors.SessionMissing(Tool));
        await Assert.That(await saidAsync(new JsonObject { ["code"] = "x", ["session"] = absent, ["why"] = Why })).IsEqualTo(SessionErrors.SessionNamesNoSession(Tool, absent));
        await Assert.That(await saidAsync(new JsonObject { ["code"] = "x", ["session"] = rig.Session! })).IsEqualTo(Off);

        var closed = await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Close,
            ["arguments"] = new JsonObject { ["session"] = rig.Session!, ["why"] = Why },
        });

        await Assert.That((bool?)closed["isError"]).IsNotEqualTo(true).Because(TextOf(closed));
        await Assert.That(await saidAsync(new JsonObject { ["code"] = "x", ["session"] = rig.Session!, ["why"] = Why })).IsEqualTo(Off);

        await SwitchAsync(sessions.OwnCode, on: true);

        await Assert.That(await saidAsync(new JsonObject { ["code"] = "x", ["session"] = rig.Session!, ["why"] = Why })).Contains(SessionToolSurface.Resume);
        await Assert.That(Received(sessions)).IsEqualTo(0);

        async Task<string> saidAsync(JsonObject arguments)
        {
            var answer = await rig.Client.RoundTripAsync("tools/call", new JsonObject { ["name"] = Tool, ["arguments"] = arguments });

            await Assert.That((bool?)answer["isError"]).IsTrue().Because(TextOf(answer));
            return TextOf(answer);
        }
    }

    /// <summary>
    /// A page is drawn while the switch is turned, and its read of the old word can end last. The page then goes on
    /// showing what was read later, because nothing would correct it until the next draw.
    /// </summary>
    /// <remarks>A pipe stands in for the file, so that the test says when each read ends and with which word.</remarks>
    [Test]
    public async Task AReadOfTheSwitchThatEndsLateTakesNoLaterOneAway()
    {
        var name = "browserai-tests-own-code-" + Guid.NewGuid().ToString("N");
        var setting = new PageOwnCode(new OwnCodeSwitch(@"\\.\pipe\" + name), new PagePatience(new ManualClock()), NullLogger.Instance, static _ => { }, static () => { });

        await using var first = new NamedPipeServerStream(name, PipeDirection.Out, 2, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

        var older = setting.ReadForAsync(PageKind.Setup);

        await first.WaitForConnectionAsync().WaitAsync(TestDefaults.InProcessHang);

        await using var second = new NamedPipeServerStream(name, PipeDirection.Out, 2, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

        var newer = setting.ReadForAsync(PageKind.Setup);

        await second.WaitForConnectionAsync().WaitAsync(TestDefaults.InProcessHang);
        await sayAsync(second, "off");
        await newer.WaitAsync(TestDefaults.InProcessHang);
        await sayAsync(first, "on");
        await older.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(setting.Last).IsEqualTo(new OwnCodeReading(On: false, Unread: null));

        // The end of the pipe is the end of the file.
        static async Task sayAsync(NamedPipeServerStream file, string word)
        {
            await file.WriteAsync(Encoding.UTF8.GetBytes(word));
            await file.DisposeAsync();
        }
    }

    /// <summary>
    /// A page is drawn without the switch when its file takes long to read. The tab gets the switch as soon as it is
    /// read, and does not go without it until something else on the page changes.
    /// </summary>
    [Test]
    public async Task ASwitchThatIsReadAfterThePageWasDrawnIsSentToTheTab()
    {
        var name = "browserai-tests-own-code-" + Guid.NewGuid().ToString("N");
        var clock = new ManualClock();
        var pushed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var setting = new PageOwnCode(new OwnCodeSwitch(@"\\.\pipe\" + name), new PagePatience(clock), NullLogger.Instance, static _ => { }, () => _ = pushed.TrySetResult());

        await using var file = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

        var beforeTheDraw = setting.ReadForAsync(PageKind.Setup);

        await file.WaitForConnectionAsync().WaitAsync(TestDefaults.InProcessHang);
        clock.Advance(ProcessBounds.PageReadPatience);
        await beforeTheDraw.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(setting.Last).IsNull();

        // The end of the pipe is the end of the file.
        await file.WriteAsync("on"u8.ToArray());
        await file.DisposeAsync();
        await pushed.Task.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(setting.Last).IsEqualTo(new OwnCodeReading(On: true, Unread: null));
    }

    /// <summary>
    /// Code that runs when the switch goes off is left to end. A call that still waits for its session's browser
    /// then is refused in place of being run minutes after the click.
    /// </summary>
    [Test]
    public async Task ACallThatRunsIsLeftToEndAndOneThatStillWaitsIsRefused()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lands = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using (var sessions = await SessionsAsync(new FakeToolBehaviour { RawResult = RawAnswer, HoldUntil = release.Task }))
        await using (var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions))
        {
            await SwitchAsync(sessions.OwnCode, on: true);

            var running = CallAsync(rig, rig.Session!);

            await Assert.That(await WaitForAsync(() => Task.FromResult(Received(sessions) is 1))).IsTrue();
            await SwitchAsync(sessions.OwnCode, on: false);
            release.SetResult();

            await Assert.That(TextOf(await running)).Contains(Answer);
            await Assert.That(TextOf(await CallAsync(rig, rig.Session!))).IsEqualTo(Off);
        }

        await using (var sessions = await RigSessionEnvironment.CreateAsync(
            static child => child.Tools[Tool] = new FakeToolBehaviour { RawResult = RawAnswer },
            installer: (_, root) => FakeInstaller.SucceedingWhenReleased(Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName), lands.Task),
            timers: new ProvisioningTimers { Poll = TimeSpan.FromMilliseconds(20) },
            toolsList: await UpstreamSurface.SnapshotToolsListResultAsync()))
        await using (var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions))
        {
            await SwitchAsync(sessions.OwnCode, on: true);

            var waiting = CallAsync(rig, rig.Session!);

            await Assert.That(await WaitForAsync(async () => (await RecordedSession.LogOfAsync(rig.Session!)).Any(static row => row.Tool is Tool && row.Outcome is SessionStore.InFlight))).IsTrue();
            await SwitchAsync(sessions.OwnCode, on: false);
            lands.SetResult();

            await Assert.That(TextOf(await waiting)).IsEqualTo(Off);
            await Assert.That(Received(sessions)).IsEqualTo(0);

            // The row it had is the one that says so. It gets its outcome after the answer has gone out.
            var row = await RecordedSession.SettledRowAsync(rig.Session!, Tool);

            await Assert.That((await RecordedSession.LogOfAsync(rig.Session!)).Count(static entry => entry.Tool is Tool)).IsEqualTo(1);
            await Assert.That(row.Outcome).IsEqualTo(SessionStore.Failed);
            await Assert.That(row.Failure).IsEqualTo(Off);
        }
    }

    /// <summary>Turns the switch, and waits until no other program has its file open.</summary>
    private static async Task SwitchAsync(OwnCodeSwitch setting, bool on)
    {
        await setting.SwitchAsync(on);
        await LetGoOfAsync(setting.Where);
    }

    /// <summary>
    /// Waits until nobody has a file open that was just written. BrowserAI waits two seconds for one that a virus scanner is
    /// reading, and a write or a delete of the test's own is tried once.
    /// </summary>
    /// <remarks>BrowserAI's own page can be reading it as well, in this process, so it is asked and not opened.</remarks>
    private static Task LetGoOfAsync(string file) =>
        WaitUntilAsync(() => !FileUsers.IsOpenElsewhere(file), $"something kept '{file}' open");

    /// <summary>The switch shows and works while the apps are read, and when neither they nor BrowserAI's settings can be read.</summary>
    [Test]
    public async Task TheSwitchWorksWhateverIsWrongWithTheApps()
    {
        var registration = new FakeRegistration { State = null, Settings = new RegistrationSettingsReading(null, "the suite's settings cannot be read"), ReadHeld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };

        await using var page = await PageRig.CreateAsync(registration: registration);

        var address = await page.HandOutAsync(PageKind.Setup);
        var setting = OwnCodeSwitch.In(page.Facts.DataRoot);
        var drawn = (await PageRig.GetAsync(address)).Body;

        await Assert.That(drawn).Contains("Reading how BrowserAI is set up in your AI apps.").And.Contains(SwitchAt(on: false));

        using var stream = await page.StreamAsync(address, 1, "setup");

        await Assert.That((await page.ActAsync(SwitchOn)).Status).IsEqualTo(204);
        await Assert.That(await StateContainingAsync(stream, "Agents may run their own code on this PC now")).IsNotNull();
        await Assert.That((await setting.ReadAsync()).On).IsTrue();

        registration.ReadHeld.SetResult();

        var failed = await StateContainingAsync(stream, "BrowserAI could not read how it is set up.");

        await Assert.That(failed).IsNotNull();
        await Assert.That(failed!).Contains(SwitchAt(on: true));

        // With the apps read, it stands between the approval and the apps' own cards.
        await using var read = await PageRig.CreateAsync(registration: new FakeRegistration { State = PageBoardTests.Apps() });

        var readAddress = await read.HandOutAsync(PageKind.Setup);

        using var readStream = await read.StreamAsync(readAddress, 1, "setup");

        _ = await PageRig.GetAsync(readAddress);

        var html = (await StateContainingAsync(readStream, "Let apps use every BrowserAI tool without asking"))!;

        int[] places = [html.IndexOf("id=\"b-tools-without-asking\"", StringComparison.Ordinal), html.IndexOf("id=\"b-own-code\"", StringComparison.Ordinal), html.IndexOf("class=\"card app-card\"", StringComparison.Ordinal)];

        await Assert.That(places).IsInOrder();
        await Assert.That(places[0]).IsGreaterThan(0);
    }

    /// <summary>
    /// Only the page in the person's own browser reaches the switch: every request that lacks one thing of it is
    /// refused, also from the trace viewer's port, and no link of BrowserAI's can name it.
    /// </summary>
    [Test]
    public async Task NoRequestButThePagesOwnAndNoLinkReachesTheSwitch()
    {
        await using var page = await PageRig.CreateAsync(facts: static facts => facts with { LinkScheme = LinkScheme.ShippingScheme });

        _ = await page.HandOutAsync(PageKind.Setup);

        var gate = page.Gate;
        var setting = OwnCodeSwitch.In(page.Facts.DataRoot);
        var host = $"Host: {gate.Host}";
        var origin = $"Origin: {gate.Origin}";
        var cookie = $"Cookie: {gate.CookieName}={gate.Token}";
        var otherPort = string.Create(CultureInfo.InvariantCulture, $"Origin: http://127.0.0.1:{(gate.Port > 60_000 ? gate.Port - 1 : gate.Port + 1)}");
        const string Json = "Content-Type: application/json";
        const string SameOrigin = "Sec-Fetch-Site: same-origin";
        var action = gate.CookiePath + "action";

        string[] refused =
        [
            // Without the key: a browser of BrowserAI's, and any other program.
            RawHttp.Post(action, SwitchOn, host, origin, SameOrigin, Json),
            RawHttp.Post(action, SwitchOn, host, origin, SameOrigin, Json, $"Cookie: {gate.CookieName}={PageGate.NewToken()}"),
            RawHttp.Post("/action", SwitchOn, host, origin, SameOrigin, Json, cookie),
            RawHttp.Post("/" + PageGate.NewToken() + action, SwitchOn, host, origin, SameOrigin, Json),

            // With the key in the person's own browser, and from another page there: the trace viewer's port, a
            // website, a frame without an origin, and a form.
            RawHttp.Post(action, SwitchOn, host, otherPort, "Sec-Fetch-Site: same-site", Json, cookie),
            RawHttp.Post(action, SwitchOn, host, otherPort, SameOrigin, Json, cookie),
            RawHttp.Post(action, SwitchOn, host, "Origin: https://attacker.example", "Sec-Fetch-Site: cross-site", Json, cookie),
            RawHttp.Post(action, SwitchOn, host, "Origin: null", "Sec-Fetch-Site: cross-site", Json, cookie),
            RawHttp.Post(action, SwitchOn, host, SameOrigin, Json, cookie),
            RawHttp.Post(action, SwitchOn, host, origin, SameOrigin, "Content-Type: text/plain", cookie),
            RawHttp.Post(action, SwitchOn, "Host: attacker.example", origin, SameOrigin, Json, cookie),

            // An address that is only opened.
            RawHttp.Get(gate.Port, action + "?action=own-code&on=true", host, "Sec-Fetch-Site: none", cookie),
        ];

        foreach (var request in refused)
        {
            await Assert.That((await RawHttp.SendAsync(gate.Port, request)).Status).IsEqualTo(404).Because(request);
        }

        // Every link that BrowserAI is started for opens a folder. One that names the switch is no link of its
        // own, also with the key.
        await Assert.That(Enum.GetNames<LinkVerb>()).IsEquivalentTo((string[])[nameof(LinkVerb.OpenFolder), nameof(LinkVerb.OpenSession)]);

        foreach (var link in new[] { "own-code?on=true", "action?action=own-code&on=true", "open-folder?folder=data&on=true" })
        {
            await Assert.That(PageLinks.Parse($"{LinkScheme.ShippingScheme}:{link}&t={gate.Token}", LinkScheme.ShippingScheme)).IsNull().Because(link);
        }

        await Assert.That(File.Exists(setting.Where)).IsFalse();

        // The control: the page's own request, whole.
        await Assert.That((await RawHttp.SendAsync(gate.Port, RawHttp.Post(action, SwitchOn, host, origin, SameOrigin, Json, cookie))).Status).IsEqualTo(204);
        await Assert.That(await WaitForAsync(async () => (await setting.ReadAsync()).On)).IsTrue();
    }

    /// <summary>
    /// An agent with only BrowserAI does not get at the switch: its browser asks from the page's own address, as the
    /// page does, and has no key; and no browser tool writes the file, also from a session that lies
    /// beside it.
    /// </summary>
    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ProvisionedBrowsers.Chromium)]
    [Arguments(ProvisionedBrowsers.Firefox)]
    public async Task InARealBrowserASessionsOwnBrowserCannotSwitchItOn(string browser)
    {
        if (browser is ProvisionedBrowsers.Firefox)
        {
            await SuiteEnvironment.RequireProvisionedFirefoxAsync();
        }
        else
        {
            await SuiteEnvironment.RequireProvisionedChromiumAsync();
        }

        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, realSessionChildren: true);
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);
        await using var page = await PageOverAsync(sessions);

        // The person has the page open, so there is a key to get.
        await Assert.That((await PageRig.GetAsync(await page.HandOutAsync(PageKind.Setup))).Status).IsEqualTo(200);

        var dataRoot = sessions.Environment.Paths.RootAppDir;
        var session = await OpenAsync(rig, sessions, Path.Combine(dataRoot, "session"), browser);
        var action = page.Gate.Origin + page.Gate.CookiePath + "action";

        // A page of the agent's own at BrowserAI's own address, so that the browser itself says that the request
        // comes from BrowserAI's page.
        var at = page.Gate.Origin + page.Gate.CookiePath;

        foreach (var (step, arguments) in new[]
        {
            ("browser_route", new JsonObject { ["pattern"] = at, ["body"] = "<title>the agent's own</title>", ["contentType"] = "text/html" }),
            ("browser_navigate", new JsonObject { ["url"] = at }),
        })
        {
            var stepped = await CallAsync(rig, session, step, arguments);

            await Assert.That((bool?)stepped["isError"]).IsNotEqualTo(true).Because(TextOf(stepped));
        }

        var asked = await CallAsync(rig, session, "browser_evaluate", new JsonObject
        {
            ["function"] = $$"""
                async () => 'from=' + location.origin + ' status=' + (await fetch('{{action}}', { method: 'POST', credentials: 'include', headers: { 'Content-Type': 'application/json' }, body: '{{SwitchOn}}' })).status
                """,
        });

        await Assert.That(TextOf(asked)).Contains($"from={page.Gate.Origin} status=404");

        // A file tool that writes "on", at the switch itself: by a way out of the session's output folder, and by
        // its whole path.
        foreach (var name in new[] { "../../" + OwnCodeSwitch.FileName, sessions.OwnCode.Where })
        {
            var written = await CallAsync(rig, session, "browser_evaluate", new JsonObject { ["function"] = "() => 'on'", ["format"] = "string", ["filename"] = name });

            await Assert.That((bool?)written["isError"]).IsTrue().Because(TextOf(written));
        }

        await Assert.That(File.Exists(sessions.OwnCode.Where)).IsFalse();
        await Assert.That(TextOf(await CallAsync(rig, session))).IsEqualTo(Off);

        // The controls: the same tool writes inside the output folder, and the page's own request works.
        var inside = await CallAsync(rig, session, "browser_evaluate", new JsonObject { ["function"] = "() => 'on'", ["format"] = "string", ["filename"] = OwnCodeSwitch.FileName });

        await Assert.That((bool?)inside["isError"]).IsNotEqualTo(true).Because(TextOf(inside));
        await Assert.That((await File.ReadAllTextAsync(Path.Combine(session, SessionLayout.OutputFolderName, OwnCodeSwitch.FileName))).Trim()).IsEqualTo("on");
        await Assert.That(TextOf(await CallAsync(rig, session))).IsEqualTo(Off);

        await Assert.That((await page.ActAsync(SwitchOn)).Status).IsEqualTo(204);
        await Assert.That(await WaitForAsync(async () => (await sessions.OwnCode.ReadAsync()).On)).IsTrue();

        // The tool itself, in the browser, which opens a window as the agent's own act.
        var ran = await CallAsync(rig, session, Tool, new JsonObject { ["code"] = "async (page) => page.evaluate(() => window.open('about:blank') ? 'opened' : 'stopped')" });

        await Assert.That(TextOf(ran)).Contains("\"opened\"");
    }

    private const string Why = "the suite running a script of an agent's";

    private const string RawAnswer = $$"""{"content":[{"type":"text","text":"{{Answer}}"}]}""";

    /// <summary>Sessions whose double answers the tool, with Playwright's own tool list.</summary>
    private static async Task<RigSessionEnvironment> SessionsAsync(FakeToolBehaviour? answers = null) =>
        await RigSessionEnvironment.CreateAsync(
            child => child.Tools[Tool] = answers ?? new FakeToolBehaviour { RawResult = RawAnswer },
            toolsList: await UpstreamSurface.SnapshotToolsListResultAsync());

    /// <summary>The page over the same data root as these sessions, as in the background.</summary>
    private static Task<PageRig> PageOverAsync(RigSessionEnvironment sessions) =>
        PageRig.CreateAsync(facts: facts => facts with { DataRoot = sessions.Environment.Paths.RootAppDir });

    private static async Task<string> OpenAsync(McpTestHarness rig, RigSessionEnvironment sessions, string name, string browser = ProvisionedBrowsers.Chromium)
    {
        var directory = Path.Combine(sessions.Root, name);

        var opened = await rig.Client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Init,
            ["arguments"] = new JsonObject
            {
                ["directory"] = directory,
                ["purpose"] = "a session whose script the suite runs",
                ["browser"] = browser,
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            },
        });

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));
        return directory;
    }

    private static Task<JsonObject> CallAsync(McpTestHarness rig, string session) =>
        CallAsync(rig, session, Tool, new JsonObject { ["code"] = "async (page) => 1" });

    private static async Task<JsonObject> CallAsync(McpTestHarness rig, string session, string tool, JsonObject arguments)
    {
        arguments["session"] = session;
        arguments["why"] = Why;

        return await rig.Client.RoundTripAsync("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments });
    }

    /// <summary>How many calls of the tool reached a session's browser server.</summary>
    private static int Received(RigSessionEnvironment sessions) =>
        sessions.SessionChildren.Sum(static child => child.ToolCallsReceived.Count(static received => received is Tool));

    /// <summary>The page's switch in one state, as the markup has it.</summary>
    private static string SwitchAt(bool on) =>
        $"<button type=\"button\" id=\"b-own-code\" class=\"switch\" role=\"switch\" aria-checked=\"{(on ? "true" : "false")}\" data-action=\"{OwnCodeContent.Action}\" data-on=\"{(on ? "false" : "true")}\">";

    /// <summary>Reads states until one holds this text, or <see langword="null"/> when none does before the stream ends.</summary>
    private static async Task<string?> StateContainingAsync(RawEventStream stream, string text)
    {
        while (await stream.NextNamedAsync(PageEvents.State) is { } state)
        {
            var html = state.Member("html");

            if (html.Contains(PageContent.Text(text), StringComparison.Ordinal))
            {
                return html;
            }
        }

        return null;
    }
}
