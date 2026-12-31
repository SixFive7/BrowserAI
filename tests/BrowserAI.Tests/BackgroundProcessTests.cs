// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Background;
using BrowserAI.Interop;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The background and the relays that reach it, as published binaries against a real Chromium: a session
/// outlives the relay that opened it, and the background's death takes every child and browser with it.
/// </summary>
/// <remarks>
/// The background runs in a job of its own, as the Task Scheduler's job holds it in production, so ending a
/// relay's job never reaches it.
/// </remarks>
[NotInParallel(nameof(BackgroundProcessTests))]
internal sealed class BackgroundProcessTests
{
    /// <summary>The name a kept folder of the stop's test carries.</summary>
    private const string StopArm = "background-stop";

    private const string BackgroundStandardErrorFile = "background-stderr.txt";

    /// <summary>What the background wrote to the shared log, its sessions' lines among them.</summary>
    private const string BackgroundLogFile = "background-log.txt";

    /// <summary>When the stop was asked, how it came out and how long it took.</summary>
    private const string StopFile = "stop.txt";

    [Test]
    [Property("Ring", "Browser")]
    public async Task ASessionOutlivesARelayThatIsKilledAndTheNextRelayFindsItsPageAsItWasLeft()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        using var scratch = await ScratchDirectory.CreateAsync("background-relay-killed");
        await using var background = await BackgroundRun.StartAsync(scratch.Path);

        var marker = $"KEPT-{Guid.NewGuid():N}";
        var session = Path.Combine(scratch.Path, "kept-across-a-relay");

        // The first relay opens the session and leaves a page in it.
        var first = await background.StartRelayAsync(scratch.Path);
        var relay = first.ProcessId;

        try
        {
            _ = await first.InitializeAsync(SliceRun.OfferedProtocolVersion);

            await CallTwiceOkAsync(first, SessionToolSurface.Init, new JsonObject
            {
                ["directory"] = session,
                ["purpose"] = "the background arm's session, kept across a relay's death",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                [IdleSetting.ParameterName] = IdleSetting.NeverWord,
            });

            _ = await CallOkAsync(first, "browser_navigate", new JsonObject
            {
                ["url"] = "data:text/html," + Uri.EscapeDataString($"<title>{marker}</title><h1>{marker}</h1><input id=typed value=left-as-it-was>"),
                ["session"] = session,
                ["why"] = "the suite leaving a page in a session whose relay it is about to kill",
            });
        }
        finally
        {
            // The relay dies the way Codex ends a server: its job is terminated, with nothing sent first.
            await first.DisposeAsync();
        }

        // The background has to have seen the first relay go: until then that relay drives the session.
        _ = await background.WaitForLineAsync($"Relay {relay.ToString(CultureInfo.InvariantCulture)}-", " disconnected; ");

        // The next relay: the page is still there.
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

    [Test]
    [Property("Ring", "Browser")]
    public async Task ASessionOutlivesARelayWhoseClientClosedItsInputAndTheNextRelayTakesItOver()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        using var scratch = await ScratchDirectory.CreateAsync("background-relay-eof");
        await using var background = await BackgroundRun.StartAsync(scratch.Path);

        var marker = $"KEPT-{Guid.NewGuid():N}";
        var session = Path.Combine(scratch.Path, "kept-across-an-eof");
        int relay;

        await using (var first = await background.StartRelayAsync(scratch.Path))
        {
            relay = first.ProcessId;

            _ = await first.InitializeAsync(SliceRun.OfferedProtocolVersion);

            await CallTwiceOkAsync(first, SessionToolSurface.Init, new JsonObject
            {
                ["directory"] = session,
                ["purpose"] = "the background arm's session, kept across a relay whose input ended",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                [IdleSetting.ParameterName] = IdleSetting.NeverWord,
            });

            _ = await CallOkAsync(first, "browser_navigate", new JsonObject
            {
                ["url"] = "data:text/html," + Uri.EscapeDataString($"<title>{marker}</title><h1>{marker}</h1>"),
                ["session"] = session,
                ["why"] = "the suite leaving a page in a session whose relay's input it is about to close",
            });

            // The relay ends on its own once its input has ended.
            await Assert.That(await first.CloseAndWaitForExitAsync(TestDefaults.ProcessHang)).IsTrue();
        }

        // The background has to have seen the first relay go: until then that relay drives the session.
        _ = await background.WaitForLineAsync($"Relay {relay.ToString(CultureInfo.InvariantCulture)}-", " disconnected; ");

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
    /// The relay holds no session, so ending it costs the session nothing: the same browser, the same page with
    /// its memory, and a profile that reads back through a close and a reopen.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The three ends are what the clients do (<c>internals/facts/ai-apps.md</c>). Claude Code closes the
    /// server's input, and kills the tree of a server that is still there by parent links; Codex terminates the
    /// job it holds the server in. The tree kill runs here with the input still open, as Claude Code before
    /// 2.1.296 did it, which is the harsher order.
    /// </para>
    /// <para>
    /// A snapshot alone would not tell a restored browser from the one that was left, so the test reads the
    /// browser's pid and creation time, a value in the page's memory, which a reload loses, and how often the
    /// site was asked for the page. The cookie set in the call before the close says that the close was clean:
    /// Chromium writes a cookie to disk up to 30 seconds after it was set, and at once on a clean close. A
    /// <c>localStorage</c> entry is on disk after about a second and says nothing about the close.
    /// </para>
    /// <para>
    /// The tree kill could reach a process that the test did not start, when its dead parent had the relay's pid;
    /// see <see cref="BackgroundRun.StartARelayNothingElseDescendsFromAsync"/>.
    /// </para>
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    [Arguments(ClientEnd.TreeKilled)]
    [Arguments(ClientEnd.InputClosed)]
    [Arguments(ClientEnd.JobTerminated)]
    public async Task HoweverAClientEndsItsServerTheSessionsBrowserPageAndProfileAreAsTheyWere(ClientEnd end)
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        using var scratch = await ScratchDirectory.CreateAsync("client-ends-its-server");
        using var site = LoopbackSite.Start();
        await using var background = await BackgroundRun.StartAsync(scratch.Path);

        var mark = $"LEFT-{Guid.NewGuid():N}";
        var session = Path.Combine(scratch.Path, "kept-however-it-ends");

        // The first client: a page, a value in its memory, and something in each store of the profile.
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

        _ = await CallOkAsync(first, "browser_navigate", new JsonObject
        {
            ["url"] = site.Url(KeptPage),
            ["session"] = session,
            ["why"] = "the suite opening a page in a session whose client is about to end its server",
        });

        var browser = background.BrowserProcess();

        // The last call before the end, so that what it leaves is as new as it can be.
        var written = await CallOkAsync(first, "browser_evaluate", new JsonObject
        {
            ["session"] = session,
            ["why"] = "the suite leaving a value in the page and one in each store of the profile, just before the end",
            ["function"] = $"() => {{ window.leftByTheFirstClient = '{mark}'; localStorage.setItem('{StoredName}', '{mark}'); document.cookie = '{StoredName}={mark}; max-age=3600; path=/'; return document.cookie; }}",
        });

        await Assert.That(TextOf(written)).Contains($"{StoredName}={mark}");

        // The end.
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

        // The background has judged the end before anything is read, or a session it lets go of a moment later
        // would be missed.
        var judged = await background.WaitForLineAsync($"Relay {relay.ToString(CultureInfo.InvariantCulture)}-", " disconnected; ");

        await Assert.That(judged).Contains("1 session(s) are left")
            .Because("a session whose client went with its browser up is kept");

        // The next client: the same browser and the same page.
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

        // The profile, out of the files a close leaves. This call's cookie is the one an unclean close loses,
        // because the browser had no time to write it by itself.
        var closing = $"CLOSING-{Guid.NewGuid():N}";
        var fresh = await CallOkAsync(second, "browser_evaluate", new JsonObject
        {
            ["session"] = session,
            ["why"] = "the suite's next client setting a cookie in the call before it closes the session",
            ["function"] = $"() => {{ document.cookie = '{ClosingName}={closing}; max-age=3600; path=/'; return document.cookie; }}",
        });

        await Assert.That(TextOf(fresh)).Contains($"{ClosingName}={closing}");

        _ = await CallOkAsync(second, SessionToolSurface.Close, new JsonObject
        {
            ["session"] = session,
            ["why"] = "the suite closing the session, so that what is read next comes from its files",
        });

        await Assert.That(await ProcessIdentity.WaitUntilGoneAsync(browser.ProcessId, browser.Created, TestDefaults.ProcessHang)).IsTrue()
            .Because("what is read next has to come from the profile's files and not from the browser that wrote them");

        // Once: it asks for what the session's last run used, so nothing is held back.
        _ = await CallOkAsync(second, SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = session,
            ["why"] = "the suite reopening the session to read its profile back",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            [IdleSetting.ParameterName] = IdleSetting.NeverWord,
        });

        _ = await CallOkAsync(second, "browser_navigate", new JsonObject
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
    /// Makes a call that BrowserAI holds back once, twice: the first open of a session whose browser is never
    /// closed for being idle, so that no countdown ends what the test reads on a slow PC. The arguments have to
    /// be the same both times.
    /// </summary>
    private static async Task<JsonObject> CallTwiceOkAsync(RawStdioClient client, string tool, JsonObject arguments)
    {
        var held = await client.RoundTripAsync("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments.DeepClone() });

        await Assert.That((bool?)held["isError"]).IsTrue().Because($"an idle setting longer than the default is held back once: {TextOf(held)}");

        return await CallOkAsync(client, tool, arguments);
    }

    /// <summary>The ways a client ends the server it started.</summary>
    internal enum ClientEnd
    {
        /// <summary>The server's tree is killed by parent links with its input still open.</summary>
        TreeKilled,

        /// <summary>The server's input is closed and it ends on its own.</summary>
        InputClosed,

        /// <summary>The job the server runs in is terminated with nothing sent first, as Codex does.</summary>
        JobTerminated,
    }

    /// <summary>The page the first client leaves.</summary>
    private const string KeptPage = "kept";

    /// <summary>The name of the first client's cookie and of its <c>localStorage</c> entry.</summary>
    private const string StoredName = "browserai-kept";

    /// <summary>The name of the cookie the next client sets in the call before it closes the session.</summary>
    private const string ClosingName = "browserai-closing";

    /// <summary>
    /// Kills a process and what descends from it by parent links, with the command Claude Code runs. Its exit
    /// code is not checked, because it reports a descendant that ended on its own as a failure.
    /// </summary>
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
    /// A background whose name another account has cannot serve anybody. It ends as a start that failed, and its log says
    /// who has the name: to say that another background of this user runs would be untrue.
    /// </summary>
    [Test]
    [NotInParallel([nameof(BackgroundProcessTests), AnotherAccountsPipe.OneAtATime])]
    [Property("Ring", "Program")]
    public async Task ABackgroundWhoseNameAnotherAccountHasEndsAndSaysWhoHasIt()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        using var root = await ScratchDirectory.CreateUnderProfileAsync("background-name-taken");

        List<string> arguments =
        [
            Program.BackgroundArgument,
            BackgroundPipe.PipeArgument,
            AnotherAccountsPipe.Name,
            Program.DataRootArgument,
            root.Path,
            .. (await PublishedBackground.HomesAsync()).Homes.Arguments,
        ];

        using var job = JobObject.CreateKillOnClose();
        using var process = await JobLauncher.Start(job, PublishedSlice.Executable, arguments, root.Path, PublishedSlice.InheritedEnvironment());

        await Assert.That(await process.WaitForExitAsync(TestDefaults.ProcessHang)).IsTrue();
        await Assert.That(process.TryReadExitCode()).IsEqualTo(1);

        var logs = Path.Combine(root.Path, "logs");
        var said = string.Join(Environment.NewLine, await Task.WhenAll(Directory.EnumerateFiles(logs).Select(path => File.ReadAllTextAsync(path))));

        await Assert.That(said).Contains(BackgroundPipe.TakenBy(await AnotherAccountsPipe.OwnerAsync()));
        await Assert.That(said).DoesNotContain("Another background already serves");
        await Assert.That(File.Exists(BackgroundRecord.PathFor(root.Path, AnotherAccountsPipe.Name))).IsFalse();
    }

    /// <summary>
    /// A recorded crash is answered at once and never held for, because waiting cannot change it, and the relay
    /// starts nothing.
    /// </summary>
    [Test]
    [Property("Ring", "Browser")]
    public async Task KillingTheBackgroundTakesEveryChildWithItAndEveryRelayAnswersWithTheCrashAtOnce()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        using var scratch = await ScratchDirectory.CreateAsync("background-death");
        await using var background = await BackgroundRun.StartAsync(scratch.Path);

        var session = Path.Combine(scratch.Path, "dies-with-its-background");

        await using var relay = await background.StartRelayAsync(scratch.Path);

        _ = await relay.InitializeAsync(SliceRun.OfferedProtocolVersion);

        _ = await CallOkAsync(relay, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "the background arm's session, which dies with its background",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        _ = await CallOkAsync(relay, "browser_navigate", new JsonObject
        {
            ["url"] = SliceRun.TargetUrl,
            ["session"] = session,
            ["why"] = "the suite bringing a browser up for the background to take down with it",
        });

        // Everything the background started is in the job, nested there through its own jobs. More than the
        // background and its console host means that a node child and a browser are up.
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

        // The relay is still there.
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
            .Because("a background that ended with no clean end recorded is a crash every relay names");
        // The published background is a build that is not installed, so its crash names the command that starts it
        // again and not the Start Menu.
        await Assert.That(TextOf(crash)).Contains("This BrowserAI is not installed, so nothing starts its background process again");
        await Assert.That(TextOf(crash)).DoesNotContain("Start Menu");

        // It held nothing, because holding cannot change a recorded crash. The relay says so itself. It can have
        // passed the call on before it saw the pipe close, and that is answered at once as well.
        var reason = await RelayRecords.ReasonsAsync(relay);

        await Assert.That(reason is RelayRecords.HeldNothing or RelayRecords.ThePipeClosed).IsTrue()
            .Because($"a recorded crash is answered without a hold, and the relay recorded '{reason}'");

        // Nothing the relay did started anything: the job is still empty.
        await Assert.That(background.JobProcessIds().Count).IsEqualTo(0);
    }

    /// <summary>
    /// The uninstall's stop. The background says why it ends before its pipe closes; otherwise each session would
    /// be recorded as closed because its client went away, though the relay is still connected.
    /// </summary>
    /// <remarks>
    /// The stop is waited for with the suite's hang detector and not with <see cref="BackgroundStop.Bound"/>,
    /// which is only how long the uninstall hook waits before it goes on: a close may take
    /// <see cref="SessionTimes.BrowserCloseCap"/>. A stop that outlasts the hook's wait keeps the scratch folder
    /// under <see cref="KeptOnRed.Root"/>, with what the background wrote, so that it shows what a slow close
    /// waited on. The sessions are opened with <c>debug</c>, because their lines below a warning go to the shared
    /// log only then.
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    public async Task ABackgroundStoppedThroughItsPipeRecordsTheStopForEverySessionItHeld()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        using var scratch = await ScratchDirectory.CreateAsync("background-stopped");
        await using var background = await BackgroundRun.StartAsync(scratch.Path);

        var browsing = Path.Combine(scratch.Path, "stopped-with-a-browser");
        var waiting = Path.Combine(scratch.Path, "stopped-with-no-browser");

        await using var relay = await background.StartRelayAsync(scratch.Path);

        _ = await relay.InitializeAsync(SliceRun.OfferedProtocolVersion);

        foreach (var session in new[] { browsing, waiting })
        {
            _ = await CallOkAsync(relay, SessionToolSurface.Init, new JsonObject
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

        _ = await CallOkAsync(relay, "browser_navigate", new JsonObject
        {
            ["url"] = SliceRun.TargetUrl,
            ["session"] = browsing,
            ["why"] = "the suite bringing a browser up for the stop to close",
        });

        // The uninstall hook's own stop, with the suite's hang detector in place of the hook's bound.
        var askedAt = DateTimeOffset.UtcNow;
        var stopping = Stopwatch.StartNew();
        var (outcome, detail) = await BackgroundStop.AskAndWaitAsync(background.Pipe, background.Record, TestDefaults.ProcessHang);
        var took = stopping.Elapsed;
        var stop = new StopTaken(askedAt, took, outcome, detail);

        // Said on every run: how close the stop came to the hook's bound.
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

        // A stop that outlasted the hook's bound keeps the folder, and the test still passes.
        if (took > BackgroundStop.Bound)
        {
            await SayAsync(await KeptOnRed.KeepAsync(await WriteTheStopAsync(relay, background, scratch.Path, stop), StopArm));
        }
    }

    /// <summary>
    /// Windows ends a background that has answered the message, and its jobs then kill every browser: a cookie
    /// younger than about 30 seconds is lost and the session's record names no close.
    /// </summary>
    /// <remarks>
    /// The message goes to this test's own background and to no other window. The background ends by itself after
    /// it, and the session's record says that the browser was closed first. How far a real sign-out lets it come
    /// within Windows' five seconds is not tested.
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    public async Task ABackgroundToldOfASignOutClosesEveryBrowserBeforeWindowsEndsIt()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        using var scratch = await ScratchDirectory.CreateAsync("background-signed-out");
        await using var background = await BackgroundRun.StartAsync(scratch.Path);

        var session = Path.Combine(scratch.Path, "signed-out-with-a-browser");

        await using var relay = await background.StartRelayAsync(scratch.Path);

        _ = await relay.InitializeAsync(SliceRun.OfferedProtocolVersion);

        _ = await CallOkAsync(relay, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = "the background arm's session, which a sign-out closes",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        _ = await CallOkAsync(relay, "browser_navigate", new JsonObject
        {
            ["url"] = SliceRun.TargetUrl,
            ["session"] = session,
            ["why"] = "the suite bringing a browser up for the sign-out to close",
        });

        var browser = background.BrowserProcess();

        await Assert.That(TopLevelWindows.SayTheSessionIsEnding(await background.HiddenWindowAsync())).IsTrue();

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

        await SayAsync($"The browser had closed {waited.Elapsed} after the background was told of the sign-out.");
        await Assert.That(await background.EndsByItselfAsync()).IsTrue();
        await Assert.That((await BackgroundRecord.ReadAsync(background.Record))!.Ended).IsEqualTo(BackgroundEnd.SessionEnding);

        var close = (await SessionLock.ReadRecordAsync(SessionPath.For(session)))!.LastClose!;

        await Assert.That(close.Value.Cause).IsEqualTo(SessionCloseCause.SignOut).Because(CloseReasons.Of(close));
        await Assert.That(CloseReasons.Of(close)).IsEqualTo($"BrowserAI closed this session at {SessionErrors.When(close.At)} because Windows was signing out or shutting down.");
    }

    /// <summary>
    /// <c>taskkill</c> without <c>/F</c> and an installer that needs a file only ask. A background that ran on after it
    /// had recorded its end would leave a later crash unnamed.
    /// </summary>
    [Test]
    [Property("Ring", "Program")]
    public async Task ABackgroundWhoseWindowIsAskedToCloseEndsAndItsRecordSaysSo()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();

        using var scratch = await ScratchDirectory.CreateAsync("background-window-closed");
        await using var background = await BackgroundRun.StartAsync(scratch.Path);

        await Assert.That(TopLevelWindows.Close(await background.HiddenWindowAsync())).IsTrue();

        await Assert.That(await background.EndsByItselfAsync()).IsTrue();
        await Assert.That((await BackgroundRecord.ReadAsync(background.Record))!.Ended).IsEqualTo(BackgroundEnd.EndCommand);
    }

    /// <summary>Writes a line to the test's own output, which a report of the run carries.</summary>
    private static Task SayAsync(string line) =>
        TestContext.Current?.OutputWriter.WriteLineAsync(line) ?? Task.CompletedTask;

    /// <summary>
    /// Ends the relay and the background, writes what the background wrote and what the stop took into the
    /// scratch folder, and answers that folder. The relay goes first, because it runs in the folder, which
    /// cannot be renamed while a process works in it.
    /// </summary>
    private static async Task<string> WriteTheStopAsync(RawStdioClient relay, BackgroundRun background, string rig, StopTaken stop)
    {
        await relay.DisposeAsync();

        await File.WriteAllTextAsync(Path.Combine(rig, BackgroundStandardErrorFile), await background.EndAsync());
        await File.WriteAllTextAsync(Path.Combine(rig, BackgroundLogFile), await background.LoggedAsync());
        await File.WriteAllTextAsync(Path.Combine(rig, StopFile), stop.Sentence + Environment.NewLine);

        return rig;
    }

    /// <summary>When the stop was asked, how long it took and how it came out.</summary>
    private sealed record StopTaken(DateTimeOffset AskedAt, TimeSpan Took, BackgroundStopOutcome Outcome, string Detail)
    {
        /// <summary>The line the test says on every run and writes into a kept folder.</summary>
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

    /// <summary>A browser process, by what tells it from a later one with its pid.</summary>
    private sealed record BrowserIdentity(int ProcessId, long Created);

    /// <summary>A published background in a job of its own, and the relays that reach it.</summary>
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

        public string Pipe { get; }

        /// <summary>Its record, which a stop through the pipe reads to wait for it.</summary>
        public string Record { get; }

        /// <summary>
        /// Starts one and waits for its pipe and its record. What it writes to its standard error is kept, each line
        /// with the moment it was read.
        /// </summary>
        public static async Task<BackgroundRun> StartAsync(string workingDirectory)
        {
            var job = JobObject.CreateKillOnClose();

            try
            {
                var environment = PublishedSlice.InheritedEnvironment();
                var pipe = PublishedBackground.NewPipeName();
                var standardError = new StringBuilder();
                var (process, pump) = await PublishedBackground.StartAsync(job, workingDirectory, environment, pipe, [], standardError, stampEachLine: true);

                return new BackgroundRun(job, process, pipe, PublishedBackground.RecordFor([], pipe), standardError, pump);
            }
            catch
            {
                job.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Ends everything in the background's job and answers what the background wrote to its standard error, read
        /// to its end. It waits for every one of those processes, because the scratch folder is renamed afterwards.
        /// </summary>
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
        public async Task<string> LoggedAsync() => await ProcessLogRecords.SinceItsCreationAsync(_process.Id, _created);

        /// <summary>Starts a relay to this background, in a job of its own.</summary>
        public async Task<RawStdioClient> StartRelayAsync(string workingDirectory) =>
            await RawStdioClient.StartAsync(
                PublishedSlice.Executable,
                [Program.McpArgument, BackgroundPipe.PipeArgument, Pipe],
                workingDirectory,
                PublishedSlice.InheritedEnvironment());

        /// <summary>
        /// Starts a relay whose pid no older process names as its parent, so that a kill of its tree by parent links
        /// reaches nothing the test did not start.
        /// </summary>
        /// <remarks>
        /// Windows gives a pid out again, and a process keeps the pid of a parent that died. The relay's handle is
        /// held from its start, so once the links are read only the relay's own children can join them.
        /// </remarks>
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

        /// <summary>Whether a process older than the given one names its pid as its parent.</summary>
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

        /// <summary>
        /// The one browser process in the background's job, found by the full path of BrowserAI's browsers and by the
        /// two switches that tell a browser from its renderers and utilities.
        /// </summary>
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
                    await SayAsync($"The background's line with '{string.Join("' and '", texts)}' was there after {waited.Elapsed}.");
                    return found.TrimEnd('\r');
                }

                if (waited.Elapsed > TestDefaults.ProcessHang)
                {
                    throw new TimeoutException($"The background had written no line with '{string.Join("' and '", texts)}' after {waited.Elapsed}. It wrote:{Environment.NewLine}{said}");
                }

                await Task.Delay(50);
            }
        }

        public IReadOnlyList<int> JobProcessIds() => _job.ProcessIds();

        /// <summary>The window through which Windows tells the background that it ends, which it makes just after its record.</summary>
        public async Task<nint> HiddenWindowAsync()
        {
            var waited = Stopwatch.StartNew();

            while (true)
            {
                var members = JobProcessIds();

                if (TopLevelWindows.All().SingleOrDefault(candidate =>
                    members.Contains(TopLevelWindows.ProcessIdOf(candidate))
                    && TopLevelWindows.ClassNameOf(candidate) is SessionEndWindow.ClassName) is var window and not 0)
                {
                    await SayAsync($"The background's hidden window was there after {waited.Elapsed}.");
                    return window;
                }

                if (waited.Elapsed > TestDefaults.ProcessHang)
                {
                    throw new TimeoutException($"The background had made no hidden window after {waited.Elapsed}.");
                }

                await Task.Delay(50);
            }
        }

        /// <summary>Whether the background ended without being ended.</summary>
        public Task<bool> EndsByItselfAsync() => _process.WaitForExitAsync(TestDefaults.ProcessHang);

        /// <summary>Ends the background by the identity recorded at its start.</summary>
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
