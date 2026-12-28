// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Coordination;
using BrowserAI.Interop;
using BrowserAI.Relay;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The background and the relays that reach it, as published binaries against a real
/// Chromium: a session outlives the relay that opened it, whichever way the relay
/// ends; the background's own death takes every child and browser with it; and every
/// relay then answers with the crash at once, starting nothing.
/// </summary>
/// <remarks>
/// <para>
/// <b>S a and R, the maintainer's words of 2026-10-08, verbatim: <i>"s a"</i> and
/// <i>"R I like option 1 and the call response"</i>.</b> One resident background holds
/// every session; a relay per client passes the client's calls to it; a session whose
/// client goes is kept while its browser is up; and a background that dies without a
/// clean end is a crash every relay names, which only the person's start clears.
/// </para>
/// <para>
/// <b>The background runs in a job of the arm's own</b>, the way the Task Scheduler's
/// shared job holds it in production, so ending a relay's job can never reach it.
/// <i>Added 2026-10-08 in place of <c>SessionHostProcessTests</c>, whose session host
/// and front the background and the relay replaced; its two arms are this file's
/// first and third, carried over with the roles renamed.</i>
/// </para>
/// </remarks>
[NotInParallel(nameof(BackgroundProcessTests))]
internal sealed class BackgroundProcessTests
{
    /// <summary>The name a kept rig of the stop's arm carries.</summary>
    private const string StopArm = "background-stop";

    /// <summary>The file in a kept rig that holds what the background wrote to its standard error.</summary>
    private const string BackgroundStandardErrorFile = "background-stderr.txt";

    /// <summary>
    /// The file in a kept rig that holds what the background wrote to the shared log, its
    /// sessions' lines among them.
    /// </summary>
    private const string BackgroundLogFile = "background-log.txt";

    /// <summary>The file in a kept rig that says when the stop was asked, how it came out and how long it took.</summary>
    private const string StopFile = "stop.txt";

    /// <summary>
    /// A session outlives a relay that is killed the way Codex ends a server, and the
    /// next relay finds its page exactly as it was left: no restore, no new browser.
    /// </summary>
    /// <remarks>
    /// <b>Planted red 2026-10-08</b>, on request, with the background
    /// stopping itself once its last relay had gone, the shape S a reversed: the second
    /// relay's <c>browser_snapshot</c> was refused at once, no background running for
    /// this build, and the session had gone with the background.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ASessionOutlivesARelayThatIsKilledAndTheNextRelayFindsItsPageAsItWasLeft()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();
        PublishedSlice.EnsureFresh();

        using var scratch = await ScratchDirectory.CreateAsync("background-relay-killed");
        await using var background = await BackgroundRun.StartAsync(scratch.Path);

        var marker = $"KEPT-{Guid.NewGuid():N}";
        var session = Path.Combine(scratch.Path, "kept-across-a-relay");

        // ---- The first relay: open the session and leave a page in it.
        var first = await background.StartRelayAsync(scratch.Path);

        try
        {
            _ = await first.InitializeAsync(SliceRun.OfferedProtocolVersion);

            await CallOkAsync(first, SessionToolSurface.Init, new JsonObject
            {
                ["directory"] = session,
                ["purpose"] = "the background arm's session, kept across a relay's death",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            });

            await CallOkAsync(first, "browser_navigate", new JsonObject
            {
                ["url"] = "data:text/html," + Uri.EscapeDataString($"<title>{marker}</title><h1>{marker}</h1><input id=typed value=left-as-it-was>"),
                ["session"] = session,
                ["why"] = "the suite leaving a page in a session whose relay it is about to kill",
            });
        }
        finally
        {
            // ⚠️ THE RELAY DIES THE WAY CODEX ENDS A SERVER: its job is closed and it
            // is terminated, with nothing sent and nothing closed first.
            await first.DisposeAsync();
        }

        // ---- The next relay: the page is still there.
        await using var second = await background.StartRelayAsync(scratch.Path);

        _ = await second.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var snapshot = await CallOkAsync(second, "browser_snapshot", new JsonObject
        {
            ["session"] = session,
            ["why"] = "the suite's next relay reading the page the dead relay left",
        });

        await Assert.That(TextOf(snapshot)).Contains(marker)
            .Because("the browser the first relay drove is the one the second relay reads, page and all");
        await Assert.That(TextOf(snapshot)).Contains("left-as-it-was");

        await DestroyAsync(second, session);
    }

    /// <summary>
    /// A session outlives a relay whose client closed its standard input, the way a
    /// client ends a server it is done with, and the next relay takes it over.
    /// </summary>
    /// <remarks>
    /// <b>Planted red 2026-10-08</b> with the defect of the arm above, the background
    /// stopping once its last relay had gone: the second relay's call was refused at
    /// once in the same words.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ASessionOutlivesARelayWhoseClientClosedItsInputAndTheNextRelayTakesItOver()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();
        PublishedSlice.EnsureFresh();

        using var scratch = await ScratchDirectory.CreateAsync("background-relay-eof");
        await using var background = await BackgroundRun.StartAsync(scratch.Path);

        var marker = $"KEPT-{Guid.NewGuid():N}";
        var session = Path.Combine(scratch.Path, "kept-across-an-eof");

        await using (var first = await background.StartRelayAsync(scratch.Path))
        {
            _ = await first.InitializeAsync(SliceRun.OfferedProtocolVersion);

            await CallOkAsync(first, SessionToolSurface.Init, new JsonObject
            {
                ["directory"] = session,
                ["purpose"] = "the background arm's session, kept across a relay whose input ended",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            });

            await CallOkAsync(first, "browser_navigate", new JsonObject
            {
                ["url"] = "data:text/html," + Uri.EscapeDataString($"<title>{marker}</title><h1>{marker}</h1>"),
                ["session"] = session,
                ["why"] = "the suite leaving a page in a session whose relay's input it is about to close",
            });

            // The relay ends on its own once its input has ended.
            await Assert.That(await first.CloseAndWaitForExitAsync(TestDefaults.ProcessHang)).IsTrue();
        }

        await using var second = await background.StartRelayAsync(scratch.Path);

        _ = await second.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var snapshot = await CallOkAsync(second, "browser_snapshot", new JsonObject
        {
            ["session"] = session,
            ["why"] = "the suite's next relay reading the page a closed relay left",
        });

        await Assert.That(TextOf(snapshot)).Contains(marker);

        await DestroyAsync(second, session);
    }

    /// <summary>
    /// Every way a client ends its server costs the session nothing: the same browser is
    /// still up, the page is the one that was left and not a copy of it, and the profile
    /// reads back through a close and a reopen.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Q356's arm, added 2026-12-26.</b> It was owed since 2026-10-03 and one question
    /// kept it open: whether it could be a hang detector and not a timing test. When a
    /// client's end closed the session's browser, the arm would have raced a close against
    /// the kill that follows the end of input by some 300 ms, and a pass would have said
    /// which of the two was faster that day. Since 2026-10-08 nothing races: the client ends
    /// a relay, which holds no session, and the browser is the background's. So the arm
    /// asserts what must hold however slow the machine is, and every wait in it is for an
    /// event, with the suite's hang detector as its bound.
    /// </para>
    /// <para>
    /// <b>The three ways are what the clients do</b>, measured 2026-10-03 and again
    /// 2026-10-08 and 2026-12-21 (internals/kb/mcp/protocol.md): Claude Code closes the server's input
    /// and then kills the server's tree by parent links, for a server that is still there;
    /// Codex terminates the job it holds the server in, and sends no end of input at all.
    /// The tree kill runs here with the input still open, which is the harsher order and the
    /// one Claude Code used before 2.1.296.
    /// </para>
    /// <para>
    /// <b>What is read, and why each.</b> The browser's pid and creation time, because a
    /// browser that was closed and reopened restores its tabs and looks the same in a
    /// snapshot. A value in the page's own memory, because a reload keeps the address and the
    /// text and loses that. The number of times the site was asked for the page, which a
    /// restore raises. And three things out of the profile after a close and a reopen: the
    /// cookie and the <c>localStorage</c> entry the first client wrote in its last call, which
    /// say that nothing of the profile went with that client, and a cookie the next client
    /// writes in the call before it closes the session, which says that the close was clean.
    /// Chromium writes a cookie to disk up to 30 s after it was set and a clean close writes it
    /// at once, so on a slow machine the first client's cookie may be on disk before the close
    /// and the second one's is not. An entry is on disk about a second after it changed, so it
    /// says nothing about the close.
    /// </para>
    /// <para>
    /// <b>The tree kill is guarded against a pid Windows used before.</b> It walks parent
    /// links, and a process whose dead parent had the relay's pid would be reached by it.
    /// The arm reads the machine's parent links first and takes another relay when an older
    /// process names its pid (<see cref="BackgroundRun.StartARelayNothingElseDescendsFromAsync"/>).
    /// </para>
    /// <para>
    /// <b>Watched red four times on 2026-12-26</b>, all three cases each time, against a
    /// published slice with one thing planted in it. A background that closes the browser of a
    /// client that went: the next client's first read is refused, because its session is not
    /// open. A background that loads the page again in the same browser: the value is gone from
    /// the page's memory, and the two arms above stay green, because a snapshot reads the same.
    /// A background that loads the page once more in a second tab: the memory is there, and the
    /// site has been asked for the page twice.
    /// A close that kills the browser it should close: the cookies are gone when the session is
    /// open again, and the entry is there.
    /// </para>
    /// </remarks>
    /// <param name="end">How the first relay ends.</param>
    /// <returns>The assertion task.</returns>
    [Test]
    [Arguments(ClientEnd.TreeKilled)]
    [Arguments(ClientEnd.InputClosed)]
    [Arguments(ClientEnd.JobTerminated)]
    public async Task HoweverAClientEndsItsServerTheSessionsBrowserPageAndProfileAreAsTheyWere(ClientEnd end)
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();
        PublishedSlice.EnsureFresh();

        using var scratch = await ScratchDirectory.CreateAsync("client-ends-its-server");
        using var site = LoopbackSite.Start();
        await using var background = await BackgroundRun.StartAsync(scratch.Path);

        var mark = $"LEFT-{Guid.NewGuid():N}";
        var session = Path.Combine(scratch.Path, "kept-however-it-ends");

        // ---- The first client: a page, a value in its memory, and a login's worth of profile.
        await using var first = await background.StartARelayNothingElseDescendsFromAsync(scratch.Path);

        _ = await first.InitializeAsync(SliceRun.OfferedProtocolVersion);

        await CallTwiceOkAsync(first, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "the background arm's session, kept however its client ends its server",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            [IdleSetting.ParameterName] = IdleSetting.NeverWord,
        });

        await CallOkAsync(first, "browser_navigate", new JsonObject
        {
            ["url"] = site.Url(KeptPage),
            ["session"] = session,
            ["why"] = "the suite opening a page in a session whose client is about to end its server",
        });

        var browser = background.BrowserProcess();

        // The last call before the end, so what it leaves is as new as it can be when the end comes.
        var written = await CallOkAsync(first, "browser_evaluate", new JsonObject
        {
            ["session"] = session,
            ["why"] = "the suite leaving a value in the page and one in each store of the profile, just before the end",
            ["function"] = $"() => {{ window.leftByTheFirstClient = '{mark}'; localStorage.setItem('{StoredName}', '{mark}'); document.cookie = '{StoredName}={mark}; max-age=3600; path=/'; return document.cookie; }}",
        });

        await Assert.That(TextOf(written)).Contains($"{StoredName}={mark}");

        // ---- The end.
        var relay = first.ProcessId;
        var relayCreated = ProcessIdentity.CreationTimeOf(relay);

        switch (end)
        {
            case ClientEnd.TreeKilled:
                await KillTheTreeAsync(relay, scratch.Path);
                break;

            case ClientEnd.InputClosed:
                await Assert.That(await first.CloseAndWaitForExitAsync(TestDefaults.ProcessHang)).IsTrue()
                    .Because("a relay ends on its own once its input has ended");
                break;

            case ClientEnd.JobTerminated:
                await first.DisposeAsync();
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(end), end, "The arm knows no such end.");
        }

        await Assert.That(await ProcessIdentity.WaitUntilGoneAsync(relay, relayCreated, TestDefaults.ProcessHang)).IsTrue()
            .Because($"the first relay, pid {relay}, was ended by {end}");

        // The background has judged the end before anything is read, so a session it lets
        // go of or a browser it closes on the way is seen here and not missed by being early.
        var judged = await background.WaitForLineAsync($"Relay {relay.ToString(CultureInfo.InvariantCulture)}-", " disconnected; ");

        await Assert.That(judged).Contains("1 session(s) are left")
            .Because("a session whose client went with its browser up is kept (S a)");

        // ---- The next client: the same browser and the same page.
        await using var second = await background.StartRelayAsync(scratch.Path);

        _ = await second.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var left = await CallOkAsync(second, "browser_evaluate", new JsonObject
        {
            ["session"] = session,
            ["why"] = "the suite's next client reading what the page still holds in memory",
            ["function"] = "() => window.leftByTheFirstClient ?? 'the page holds no value'",
        });

        await Assert.That(TextOf(left)).Contains(mark)
            .Because("the page is the one the first client left, with its memory, and not a reload of it");
        await Assert.That(background.BrowserProcess()).IsEqualTo(browser)
            .Because("the browser is the process the first client's calls started");
        await Assert.That(site.Requests.Count(request => request.Name is KeptPage)).IsEqualTo(1)
            .Because("the page was loaded once, by the first client");

        // ---- The profile, out of the files a close leaves. The cookie of this call is the one a
        // close that is not clean loses, because the browser has had no time to write it by itself.
        var closing = $"CLOSING-{Guid.NewGuid():N}";
        var fresh = await CallOkAsync(second, "browser_evaluate", new JsonObject
        {
            ["session"] = session,
            ["why"] = "the suite's next client setting a cookie in the call before it closes the session",
            ["function"] = $"() => {{ document.cookie = '{ClosingName}={closing}; max-age=3600; path=/'; return document.cookie; }}",
        });

        await Assert.That(TextOf(fresh)).Contains($"{ClosingName}={closing}");

        await CallOkAsync(second, SessionToolSurface.Close, new JsonObject
        {
            ["session"] = session,
            ["why"] = "the suite closing the session, so that what is read next comes from its files",
        });

        await Assert.That(await ProcessIdentity.WaitUntilGoneAsync(browser.ProcessId, browser.Created, TestDefaults.ProcessHang)).IsTrue()
            .Because("what is read next has to come from the profile's files and not from the browser that wrote them");

        // Once: what it asks for is what the session's last run used, so nothing is held back.
        await CallOkAsync(second, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = session,
            ["why"] = "the suite reopening the session to read its profile back",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            [IdleSetting.ParameterName] = IdleSetting.NeverWord,
        });

        await CallOkAsync(second, "browser_navigate", new JsonObject
        {
            ["url"] = site.Url("read-back"),
            ["session"] = session,
            ["why"] = "the suite opening another page of the same origin in the reopened session",
        });

        var stored = await CallOkAsync(second, "browser_evaluate", new JsonObject
        {
            ["session"] = session,
            ["why"] = "the suite reading back what both clients stored in the profile",
            ["function"] = $"() => `cookies ${{document.cookie}} and entry ${{localStorage.getItem('{StoredName}')}}`",
        });

        await Assert.That(TextOf(stored)).Contains($"{ClosingName}={closing}")
            .Because("the close was clean: it wrote the cookie that was set in the call before it");
        await Assert.That(TextOf(stored)).Contains($"{StoredName}={mark}")
            .Because("the cookie the first client set reads back after that client ended its server");
        await Assert.That(TextOf(stored)).Contains($"and entry {mark}")
            .Because("the entry the first client stored reads back after that client ended its server");

        await DestroyAsync(second, session);
    }

    /// <summary>
    /// Makes a call that BrowserAI holds back once, twice: the first open of a session whose
    /// browser is never closed for being idle, so that no countdown can end what the arm
    /// reads however slow the machine is.
    /// </summary>
    /// <param name="client">The relay.</param>
    /// <param name="tool">The tool.</param>
    /// <param name="arguments">Its arguments, the same both times, which is what lets the second through.</param>
    /// <returns>The second call's result.</returns>
    private static async Task<JsonObject> CallTwiceOkAsync(RawStdioClient client, string tool, JsonObject arguments)
    {
        var held = await client.RoundTripAsync("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments.DeepClone() });

        await Assert.That((bool?)held["isError"]).IsTrue().Because($"an idle setting longer than the default is held back once: {TextOf(held)}");

        return await CallOkAsync(client, tool, arguments);
    }

    /// <summary>The ways a client ends the server it started.</summary>
    internal enum ClientEnd
    {
        /// <summary>The server's tree is killed by parent links with its input still open, which Claude Code does to a server that has not ended.</summary>
        TreeKilled,

        /// <summary>The server's input is closed and it ends on its own, which a server that answers Claude Code's close in time does.</summary>
        InputClosed,

        /// <summary>The job the server runs in is terminated with nothing sent first, which Codex does.</summary>
        JobTerminated,
    }

    /// <summary>The page the first client leaves.</summary>
    private const string KeptPage = "kept";

    /// <summary>The name of the first client's cookie and of its <c>localStorage</c> entry.</summary>
    private const string StoredName = "browserai-kept";

    /// <summary>The name of the cookie the next client sets in the call before it closes the session.</summary>
    private const string ClosingName = "browserai-closing";

    /// <summary>Kills a process and what descends from it by parent links, with the command Claude Code runs.</summary>
    /// <remarks>
    /// The command's exit code is not asserted: it reports a descendant that ended on its own
    /// in the meantime as a failure. What the arm needs is that the relay is gone, which it
    /// reads from the relay's own identity.
    /// </remarks>
    /// <param name="processId">The process, whose handle the caller holds.</param>
    /// <param name="workingDirectory">The command's working directory.</param>
    /// <returns>A task that ends when the command has.</returns>
    private static async Task KillTheTreeAsync(int processId, string workingDirectory)
    {
        var pid = processId.ToString(CultureInfo.InvariantCulture);
        var kill = await ChildRunner.RunAsync(Path.Combine(Environment.SystemDirectory, "taskkill.exe"), ["/PID", pid, "/T", "/F"], workingDirectory, TestDefaults.ProcessHang);

        if (!kill.Exited)
        {
            throw new TimeoutException($"The tree kill of pid {pid} had not ended after {TestDefaults.ProcessHang}.");
        }
    }

    /// <summary>
    /// Killing the background takes every child and browser it started with it, and
    /// the relay still connected then answers its next call with the crash at once,
    /// naming the exit code it read, and starts nothing.
    /// </summary>
    /// <remarks>
    /// <b>The crash text is R's</b>, the maintainer's words of 2026-10-08 accepting it:
    /// <i>"r ok"</i>. It is answered at once and never after the hold, because
    /// waiting cannot change a recorded crash. <b>Planted red 2026-10-08</b> with the
    /// record no longer written at the background's start: the relay answered that no
    /// background runs for this build, where the crash was expected.
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task KillingTheBackgroundTakesEveryChildWithItAndEveryRelayAnswersWithTheCrashAtOnce()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();
        PublishedSlice.EnsureFresh();

        using var scratch = await ScratchDirectory.CreateAsync("background-death");
        await using var background = await BackgroundRun.StartAsync(scratch.Path);

        var session = Path.Combine(scratch.Path, "dies-with-its-background");

        await using var relay = await background.StartRelayAsync(scratch.Path);

        _ = await relay.InitializeAsync(SliceRun.OfferedProtocolVersion);

        await CallOkAsync(relay, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "the background arm's session, which dies with its background",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await CallOkAsync(relay, "browser_navigate", new JsonObject
        {
            ["url"] = SliceRun.TargetUrl,
            ["session"] = session,
            ["why"] = "the suite bringing a browser up for the background to take down with it",
        });

        // Everything the background started is in the arm's job, nested there through
        // its own jobs. More than the background and its console host means a node
        // child and a browser are up.
        await Assert.That(background.JobProcessIds().Count).IsGreaterThan(2).Because("a session's node child and its browser should be up");

        background.Kill();

        var waited = Stopwatch.StartNew();

        while (background.JobProcessIds().Count is not 0)
        {
            if (waited.Elapsed > TestDefaults.ProcessHang)
            {
                throw new TimeoutException(
                    $"The background was killed and these processes of its tree were still alive {waited.Elapsed.TotalSeconds:F1} s later: "
                    + string.Join(", ", background.JobProcessIds()));
            }

            await Task.Delay(100);
        }

        // The relay is still there, and answers the next call with the crash at once.
        var answered = Stopwatch.StartNew();
        var crash = await relay.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_snapshot",
            ["arguments"] = new JsonObject
            {
                ["session"] = session,
                ["why"] = "the suite calling after the background died",
            },
        });

        await Assert.That((bool?)crash["isError"]).IsTrue();
        await Assert.That(TextOf(crash)).Contains("crashed")
            .Because("a background that ended with no clean end recorded is a crash every relay names (R)");
        // The published background is a build that is not installed, so since round 2
        // of the texts review, 2026-10-10, #136, its crash names the command that starts
        // it again and not the Start Menu (previously this held "Only that person can
        // restart it", the installed build's form).
        await Assert.That(TextOf(crash)).Contains("This BrowserAI is not installed, so nothing starts its background process again");
        await Assert.That(TextOf(crash)).DoesNotContain("Start Menu");
        await Assert.That(answered.Elapsed).IsLessThan(RelayConstants.HoldBound)
            .Because("a recorded crash is answered at once; holding cannot change it");

        // Nothing the relay did started anything: the arm's job is still empty.
        await Assert.That(background.JobProcessIds().Count).IsEqualTo(0);
    }

    /// <summary>
    /// A background stopped through its pipe, the uninstall's stop, closes every session
    /// it holds and each one records the stop: one with a browser up and one with none,
    /// while the relay that opened them is still connected.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-10-10 for the texts review's #24</b>: the background gave its
    /// sessions no reason when it ended, so the one with a browser was recorded as shut
    /// down when its client went away, and the one without as let go because its client
    /// went away. Neither client had gone. The background says why it ends before its
    /// pipe closes, so the relay's connection ending with it changes neither record.
    /// </para>
    /// <para>
    /// <b>Planted red 2026-10-10</b> against a background whose end gave no reason: the
    /// session with a browser recorded <see cref="SessionCloseCause.ServerShutDown"/> and
    /// the one without recorded <see cref="SessionCloseCause.Released"/>.
    /// </para>
    /// <para>
    /// ⚠️ <b>The stop is waited for with the suite's hang detector since 2026-10-14, the
    /// maintainer's 171</b>, in his words verbatim: <i>"171 your recommendations"</i>.
    /// <i>Previously with <see cref="BackgroundStop.Bound"/>, the uninstall hook's 45 s.</i>
    /// That bound is how long the hook waits before it goes on to remove the task and the
    /// registrations, and the product does not promise a background ends within it: each
    /// session's close gives its browser <see cref="SessionTimes.BrowserCloseCap"/>, a
    /// minute, and <see cref="BackgroundStop"/> leaves a slower close to Velopack's kill
    /// after the hook. In the PowerShell half of the gate at <c>24202002</c> this arm's
    /// session with a browser took 42.1 s from the stop to the start of its registry
    /// reap, and the background had not ended when the 45 s ran out (the hazard index).
    /// The same interval in every machine-wide process log of 2026-10-10 to 2026-10-14,
    /// over all 106 of this arm's stops: 0.19 s at the shortest, a median of 3.8 s, 12
    /// over 20 s and 42.1 s at the longest. What the slow ones waited on was not read,
    /// since a session's own log is the background's standard error, which the harness
    /// dropped, and its record goes with the arm's scratch. <b>Planted red
    /// 2026-10-14</b> in a filtered run, with the nine processes of the arm's own Chromium
    /// held suspended for 50 s through the close by the rig, in a change never committed:
    /// the hook's bound answered <see cref="BackgroundStopOutcome.StillRunning"/>, in the
    /// gate's own words, <i>"was still closing its sessions after 45 s, when the hook moved
    /// on"</i>; and with the hang detector the same plant's stop answered
    /// <see cref="BackgroundStopOutcome.Ended"/> after 50.2 s and both sessions read
    /// <see cref="SessionCloseCause.Stopped"/>.
    /// </para>
    /// <para>
    /// ⚠️ <b>A stop that outlasts the hook's 45 s keeps the rig, and the arm still
    /// passes</b>, since 2026-10-14: the build's choice, for the maintainer's review,
    /// within his 171, so that the next slow close names what it waited on. The arm says
    /// on every run when it asked the stop and how long the stop took, in its own output,
    /// which a gate's report carries; and when the stop outlasted
    /// <see cref="BackgroundStop.Bound"/>, or the arm is red, it ends the relay and the
    /// background, writes what the background wrote to its standard error into the
    /// scratch folder, each line opening with the moment it was read, beside that
    /// sentence, and moves the folder under <see cref="KeptOnRed.Root"/>, which every gate
    /// driver copies into its run's records. The session folders in it hold each
    /// session's record, every close with its reason and the browser's exit code. In the
    /// plant's green run the kept capture had the stop at 07:17:58.585Z, the session with
    /// no browser let go 30 ms later, and nothing more until its browser server's exit at
    /// 07:18:48.783Z, the end of the 50 s hold.
    /// </para>
    /// <para>
    /// ⚠️ <i>Corrected 2026-12-28 with the maintainer's 256 a by addition</i>: a session's lines
    /// go to the shared log and no longer to the background's standard error, and below a
    /// warning only with <c>debug</c> on. So both sessions are opened with it, and a kept rig
    /// has the background's lines of that log beside the capture.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ABackgroundStoppedThroughItsPipeRecordsTheStopForEverySessionItHeld()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();
        PublishedSlice.EnsureFresh();

        using var scratch = await ScratchDirectory.CreateAsync("background-stopped");
        await using var background = await BackgroundRun.StartAsync(scratch.Path);

        var browsing = Path.Combine(scratch.Path, "stopped-with-a-browser");
        var waiting = Path.Combine(scratch.Path, "stopped-with-no-browser");

        await using var relay = await background.StartRelayAsync(scratch.Path);

        _ = await relay.InitializeAsync(SliceRun.OfferedProtocolVersion);

        foreach (var session in new[] { browsing, waiting })
        {
            await CallOkAsync(relay, SessionToolSurface.Init, new JsonObject
            {
                ["directory"] = session,
                ["purpose"] = "the background arm's session, which a stop through the pipe closes",
                ["debug"] = true,
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            });
        }

        await CallOkAsync(relay, "browser_navigate", new JsonObject
        {
            ["url"] = SliceRun.TargetUrl,
            ["session"] = browsing,
            ["why"] = "the suite bringing a browser up for the stop to close",
        });

        // The uninstall hook's own stop, waited for with the suite's hang detector and
        // not the hook's 45 s: see the remarks.
        var askedAt = DateTimeOffset.UtcNow;
        var stopping = Stopwatch.StartNew();
        var (outcome, detail) = await BackgroundStop.AskAndWaitAsync(background.Pipe, background.Record, TestDefaults.ProcessHang);
        var took = stopping.Elapsed;
        var stop = new StopTaken(askedAt, took, outcome, detail);

        // On every run, as the Firefox front-door arm says its screenshot's time: how close
        // the stop came to the hook's 45 s.
        await SayAsync(stop.Sentence);

        try
        {
            await Assert.That(outcome).IsEqualTo(BackgroundStopOutcome.Ended).Because(detail);

            foreach (var session in new[] { browsing, waiting })
            {
                var close = (await SessionLock.ReadRecordAsync(SessionPath.For(session)))!.LastClose!;

                await Assert.That(close.Value.Cause).IsEqualTo(SessionCloseCause.Stopped).Because($"{session}: {CloseReasons.Of(close)}");
            }
        }
        catch (Exception failure)
        {
            throw await KeptOnRed.KeepAsync(await WriteTheStopAsync(relay, background, scratch.Path, stop), failure, StopArm);
        }

        // ⚠️ A STOP THAT OUTLASTED THE HOOK'S 45 s KEEPS THE RIG, and the arm still passes:
        // see the remarks.
        if (took > BackgroundStop.Bound)
        {
            await SayAsync(await KeptOnRed.KeepAsync(await WriteTheStopAsync(relay, background, scratch.Path, stop), StopArm));
        }
    }

    /// <summary>
    /// A background that Windows tells of a sign-out closes the browser of every session it
    /// holds before it lets go of the message, and each session says why it was closed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-12-28.</b> Until then the background marked its own record as a clean end
    /// and returned, Windows ended it, and its jobs killed every browser: a cookie younger than
    /// about 30 s was lost, and the session's record named no close.
    /// </para>
    /// <para>
    /// <b>The message is posted to this arm's own background and to no other window</b>, found
    /// by its class among the windows of the arm's job. Nobody ends the process here, which is
    /// what makes the arm say something: the job still stands and the background still runs, so
    /// the only thing that can have ended the browser is its own close. How far a real sign-out
    /// lets it come within Windows' five seconds is not what this holds.
    /// </para>
    /// <para>
    /// Without the repair, the call of <see cref="SessionManager.CloseEverySessionAsync"/> in the
    /// window's callback, the background's record says that the session is ending and the wait
    /// for the browser to end runs out.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task ABackgroundToldOfASignOutClosesEveryBrowserBeforeWindowsEndsIt()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();
        PublishedSlice.EnsureFresh();

        using var scratch = await ScratchDirectory.CreateAsync("background-signed-out");
        await using var background = await BackgroundRun.StartAsync(scratch.Path);

        var session = Path.Combine(scratch.Path, "signed-out-with-a-browser");

        await using var relay = await background.StartRelayAsync(scratch.Path);

        _ = await relay.InitializeAsync(SliceRun.OfferedProtocolVersion);

        await CallOkAsync(relay, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "the background arm's session, which a sign-out closes",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await CallOkAsync(relay, "browser_navigate", new JsonObject
        {
            ["url"] = SliceRun.TargetUrl,
            ["session"] = session,
            ["why"] = "the suite bringing a browser up for the sign-out to close",
        });

        var browser = background.BrowserProcess();
        var members = background.JobProcessIds();
        var window = TopLevelWindows.All().Single(candidate =>
            members.Contains(TopLevelWindows.ProcessIdOf(candidate))
            && TopLevelWindows.ClassNameOf(candidate) is SessionEndWindow.ClassName);

        await Assert.That(TopLevelWindows.SayTheSessionIsEnding(window)).IsTrue();

        var waited = Stopwatch.StartNew();

        while (background.JobProcessIds().Contains(browser.ProcessId))
        {
            if (waited.Elapsed > TestDefaults.ProcessHang)
            {
                var told = (await BackgroundRecord.ReadAsync(background.Record))?.Ended;

                throw new TimeoutException($"The background was told of a sign-out and its browser still ran after {waited.Elapsed}; its record says its end was: {told?.ToString() ?? "nothing"}.");
            }

            await Task.Delay(50);
        }

        await Assert.That(background.JobProcessIds()).Contains(TopLevelWindows.ProcessIdOf(window)).Because("the background still runs, so nothing but its own close ended the browser");
        await Assert.That((await BackgroundRecord.ReadAsync(background.Record))!.Ended).IsEqualTo(BackgroundEnd.SessionEnding);

        var close = (await SessionLock.ReadRecordAsync(SessionPath.For(session)))!.LastClose!;

        await Assert.That(close.Value.Cause).IsEqualTo(SessionCloseCause.SignOut).Because(CloseReasons.Of(close));
        await Assert.That(CloseReasons.Of(close)).IsEqualTo($"BrowserAI closed this session at {SessionErrors.When(close.At)} because Windows was signing out or shutting down.");
    }

    /// <summary>Writes a line to the arm's own output, which a gate's report carries on a green run too.</summary>
    /// <param name="line">The line.</param>
    /// <returns>The write.</returns>
    private static Task SayAsync(string line) =>
        TestContext.Current?.OutputWriter.WriteLineAsync(line) ?? Task.CompletedTask;

    /// <summary>
    /// Ends the arm's relay and background, and writes into the arm's scratch folder what
    /// the background wrote to its standard error and what the stop took.
    /// </summary>
    /// <remarks>
    /// <b>The relay first and then the background's job</b>, as the Firefox front-door arm
    /// does it: the relay runs in the scratch folder, which a folder cannot be renamed
    /// under, and the job's close lets the session folders go. Both disposals are
    /// idempotent, so the arm's own after this find nothing left.
    /// </remarks>
    /// <param name="relay">The arm's relay.</param>
    /// <param name="background">The arm's background.</param>
    /// <param name="rig">The arm's scratch folder.</param>
    /// <param name="stop">What the stop took.</param>
    /// <returns>The scratch folder, ready to keep.</returns>
    private static async Task<string> WriteTheStopAsync(RawStdioClient relay, BackgroundRun background, string rig, StopTaken stop)
    {
        await relay.DisposeAsync();

        await File.WriteAllTextAsync(Path.Combine(rig, BackgroundStandardErrorFile), await background.EndAsync());
        await File.WriteAllTextAsync(Path.Combine(rig, BackgroundLogFile), await background.LoggedAsync());
        await File.WriteAllTextAsync(Path.Combine(rig, StopFile), stop.Sentence + Environment.NewLine);

        return rig;
    }

    /// <summary>When the stop was asked, how long it took and how it came out.</summary>
    /// <param name="AskedAt">When the arm asked it.</param>
    /// <param name="Took">How long the hook's stop took to answer.</param>
    /// <param name="Outcome">How it came out.</param>
    /// <param name="Detail">The hook's sentence.</param>
    private sealed record StopTaken(DateTimeOffset AskedAt, TimeSpan Took, BackgroundStopOutcome Outcome, string Detail)
    {
        /// <summary>The line the arm says on every run and writes into a kept rig.</summary>
        public string Sentence =>
            string.Create(
                CultureInfo.InvariantCulture,
                $"The stop through the pipe was asked at {AskedAt:O} and answered {Outcome} after {Took.TotalMilliseconds:F0} ms; the uninstall hook waits {BackgroundStop.Bound.TotalSeconds:F0} s. {Detail}");
    }

    private static async Task DestroyAsync(RawStdioClient client, string session) =>
        _ = await client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = SessionToolSurface.Destroy,
            ["arguments"] = new JsonObject
            {
                ["directory"] = session,
                ["why"] = "the suite cleaning up its session",
            },
        });

    /// <summary>Calls a tool and requires an answer that is not an error.</summary>
    /// <param name="client">The relay.</param>
    /// <param name="tool">The tool.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <returns>The result.</returns>
    private static async Task<JsonObject> CallOkAsync(RawStdioClient client, string tool, JsonObject arguments)
    {
        var result = await client.RoundTripAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        });

        if ((bool?)result["isError"] is true)
        {
            throw new InvalidOperationException($"'{tool}' was refused: {TextOf(result)}{Environment.NewLine}{client.StandardErrorSoFar()}");
        }

        return result;
    }

    private static string TextOf(JsonObject result) =>
        string.Concat((result["content"]?.AsArray() ?? [])
            .Select(block => (string?)block?["text"] ?? string.Empty));

    /// <summary>A browser process, by what tells it from a later one with its pid.</summary>
    /// <param name="ProcessId">Its pid.</param>
    /// <param name="Created">Its creation time, as a Windows FILETIME.</param>
    private sealed record BrowserIdentity(int ProcessId, long Created);

    /// <summary>A published background in a job of the arm's own, and the relays that reach it.</summary>
    private sealed class BackgroundRun : IAsyncDisposable
    {
        private readonly JobObject _job;
        private readonly LaunchedProcess _process;
        private readonly long _created;
        private readonly StringBuilder _standardError;
        private readonly Task _standardErrorPump;

        private BackgroundRun(JobObject job, LaunchedProcess process, string pipe, string record, StringBuilder standardError, Task standardErrorPump)
        {
            _job = job;
            _process = process;
            _created = ProcessIdentity.CreationTimeOf(process.Id);
            _standardError = standardError;
            _standardErrorPump = standardErrorPump;
            Record = record;
            Pipe = pipe;
        }

        /// <summary>The pipe it serves.</summary>
        public string Pipe { get; }

        /// <summary>Its record, which a stop through the pipe reads to wait for it.</summary>
        public string Record { get; }

        /// <summary>Starts one and waits for its pipe and its record.</summary>
        /// <remarks>
        /// What it writes to its standard error is kept, each line with the moment it was
        /// read, and a kept rig carries it (<see cref="EndAsync"/>). <i>Added 2026-10-14 with the
        /// maintainer's 171; previously dropped.</i> <i>Corrected 2026-12-28 with the maintainer's
        /// 256 a (previously "a session's own log has no other destination")</i>: that is in the
        /// shared log, <see cref="LoggedAsync"/>.
        /// </remarks>
        /// <param name="workingDirectory">Its working directory.</param>
        /// <returns>The run.</returns>
        public static async Task<BackgroundRun> StartAsync(string workingDirectory)
        {
            var job = JobObject.CreateKillOnClose();

            try
            {
                var environment = PublishedSlice.InheritedEnvironment();
                var pipe = PublishedBackground.NewPipeName();
                var standardError = new StringBuilder();
                var (process, pump) = await PublishedBackground.StartAsync(job, workingDirectory, environment, pipe, [], standardError, stampEachLine: true);

                return new BackgroundRun(job, process, pipe, PublishedBackground.RecordFor(environment, [], pipe), standardError, pump);
            }
            catch
            {
                job.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Ends everything in the background's job and answers what the background wrote to
        /// its standard error, read to its end.
        /// </summary>
        /// <remarks>
        /// The job's close takes the background and every process it started, so the pipe
        /// reaches its end and the capture is whole; the wait for it is a hang detector. The
        /// disposal after it finds nothing left to end. <i>Since 2026-12-26 it waits for every one
        /// of those processes</i> (<see cref="EndedTree"/>), because the scratch folder is kept
        /// by a rename afterwards, and the capture ends with how long that took.
        /// </remarks>
        /// <returns>The capture, each line opening with the moment it was read.</returns>
        public async Task<string> EndAsync()
        {
            var ended = await EndedTree.CloseAsync(_job);
            var complete = true;

            try
            {
                await _standardErrorPump.WaitAsync(TestDefaults.ProcessHang);
            }
            catch (TimeoutException)
            {
                complete = false;
            }

            lock (_standardError)
            {
                return _standardError
                    + (complete ? string.Empty : $"<the background's standard error had not ended {TestDefaults.ProcessHang} after its job was closed>{Environment.NewLine}")
                    + $"<its tree: {ended}>{Environment.NewLine}";
            }
        }

        /// <summary>What the background wrote to the shared log, whole once it has ended.</summary>
        /// <returns>Its records.</returns>
        public async Task<string> LoggedAsync() => await ProcessLogRecords.SinceItsCreationAsync(_process.Id, _created);

        /// <summary>Starts a relay to this background, in a job of its own.</summary>
        /// <param name="workingDirectory">Its working directory.</param>
        /// <returns>The relay.</returns>
        public async Task<RawStdioClient> StartRelayAsync(string workingDirectory) =>
            await RawStdioClient.StartAsync(
                PublishedSlice.Executable,
                [Program.McpArgument, BackgroundPipe.PipeArgument, Pipe],
                workingDirectory,
                PublishedSlice.InheritedEnvironment());

        /// <summary>
        /// Starts a relay to this background whose pid no older process names as its parent,
        /// so a kill of its tree by parent links reaches nothing the arm did not start.
        /// </summary>
        /// <remarks>
        /// Windows hands out a pid again once its process has gone, and a process keeps the
        /// pid of a parent that died. A tree kill follows that link and compares no creation
        /// time that anything documents. The relay's handle is held from its start, so once
        /// this has read the links nothing new can join them but the relay's own children.
        /// </remarks>
        /// <param name="workingDirectory">Its working directory.</param>
        /// <returns>The relay.</returns>
        public async Task<RawStdioClient> StartARelayNothingElseDescendsFromAsync(string workingDirectory)
        {
            while (true)
            {
                var relay = await StartRelayAsync(workingDirectory);
                var created = ProcessIdentity.CreationTimeOf(relay.ProcessId);

                if (!IsNamedByAnOlderProcess(relay.ProcessId, created))
                {
                    return relay;
                }

                await relay.DisposeAsync();
            }
        }

        /// <summary>Whether a process older than the given one names it as its parent.</summary>
        /// <param name="processId">The process.</param>
        /// <param name="created">Its creation time.</param>
        /// <returns>Whether one does, which means it names a process that had the pid before.</returns>
        private static bool IsNamedByAnOlderProcess(int processId, long created)
        {
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    if (ParentProcess.IdOfUnlessGone(process.Id) != processId)
                    {
                        continue;
                    }

                    try
                    {
                        if (ProcessIdentity.CreationTimeOf(process.Id) < created)
                        {
                            return true;
                        }
                    }
                    catch (Win32Exception)
                    {
                        // It ended between the two reads, so there is nothing for a kill to reach.
                    }
                }
            }

            return false;
        }

        /// <summary>The one browser process in the background's job, by pid and creation time.</summary>
        /// <remarks>
        /// By the full path of the browsers BrowserAI provisioned and by the two switches
        /// that tell a browser from its renderers and utilities, never by an image name.
        /// </remarks>
        /// <returns>Its identity.</returns>
        /// <exception cref="InvalidOperationException">The job holds none, or more than one.</exception>
        public BrowserIdentity BrowserProcess()
        {
            var members = JobProcessIds();

            var browsers = members
                .Where(pid => ProcessCommandLine.ImagePathOf(pid)?.StartsWith(BrowserAiPaths.BrowsersDirectory, StringComparison.OrdinalIgnoreCase) is true
                    && ProcessCommandLine.Of(pid) is { } line
                    && line.Contains("--remote-debugging-pipe", StringComparison.Ordinal)
                    && !line.Contains("--type=", StringComparison.Ordinal))
                .ToList();

            return browsers is [var only]
                ? new BrowserIdentity(only, ProcessIdentity.CreationTimeOf(only))
                : throw new InvalidOperationException($"The background's job should hold one browser and holds {browsers.Count}, among the processes {string.Join(", ", members)}.");
        }

        /// <summary>Waits until the background has written a line that carries every given text.</summary>
        /// <param name="texts">The texts.</param>
        /// <returns>The line.</returns>
        /// <exception cref="TimeoutException">It had not within the suite's hang detector.</exception>
        public async Task<string> WaitForLineAsync(params string[] texts)
        {
            var waited = Stopwatch.StartNew();

            while (true)
            {
                string said;

                lock (_standardError)
                {
                    said = _standardError.ToString();
                }

                if (said.Split('\n').FirstOrDefault(line => texts.All(text => line.Contains(text, StringComparison.Ordinal))) is { } found)
                {
                    return found.TrimEnd('\r');
                }

                if (waited.Elapsed > TestDefaults.ProcessHang)
                {
                    throw new TimeoutException($"The background had written no line with '{string.Join("' and '", texts)}' after {waited.Elapsed}. It wrote:{Environment.NewLine}{said}");
                }

                await Task.Delay(50);
            }
        }

        /// <summary>Every process in the background's job, its own included.</summary>
        /// <returns>The pids.</returns>
        public IReadOnlyList<int> JobProcessIds() => _job.ProcessIds();

        /// <summary>Terminates the background by the identity recorded at its start.</summary>
        public void Kill() => ProcessIdentity.Terminate(_process.Id, _created);

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            _job.Dispose();
            _process.Dispose();

            try
            {
                File.Delete(Record);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // Left for the next run: a stale record names a pid that is gone.
            }

            return ValueTask.CompletedTask;
        }
    }
}
