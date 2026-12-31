// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// Nothing cuts a clean close short: a resume, a release and a shutdown that meet a close in flight wait for
/// it, up to the close cap. Only a destroy goes ahead, because it deletes what the close would save.
/// </summary>
/// <remarks>
/// A child ended through its stdin while its browser is closing force-kills that browser about 1 ms later
/// (<c>@playwright/mcp</c> 0.0.82), and what the browser had not written to disk is lost.
///
/// The tests without a browser hold the double's close open and read from the log that somebody waits for it.
/// </remarks>
internal sealed class CloseOrderingTests
{
    /// <summary>What a resume that waits for a close in flight logs.</summary>
    private const string ReopenWaits = "opens the session again once it has";

    /// <summary>What a teardown that waits for a close in flight logs.</summary>
    private const string TeardownWaits = "before its child is ended";

    /// <summary>What the session logs when the caller of its own close stops waiting for it.</summary>
    private const string CallerLeft = "stopped waiting for its answer";

    /// <summary>What a destroy that cuts a close in flight short logs.</summary>
    private const string CutShort = "cut the close in flight";

    /// <summary>What the log says when the idle close ran out its cap.</summary>
    private const string UnansweredIdleClose = "did not answer its idle close within";

    /// <summary>What the log says when the close at the background's end ran out its cap.</summary>
    private const string UnansweredCloseAtShutdown = "at shutdown; its child is ended";

    /// <summary>The cookie the tests with a real browser write before the close.</summary>
    private const string CookieName = "written-before-the-close";

    private const string CookieValue = "kept";

    /// <summary>The idle period of the tests that drive the timer. Their clock is moved by hand, so nothing waits for it.</summary>
    private static readonly TimeSpan ShortPeriod = TimeSpan.FromMilliseconds(800);

    [Test]
    public async Task AResumeThatMeetsAnIdleCloseStillWaitingWaitsForItAndThenReopens()
    {
        var clock = new ManualClock();
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var rig = await RigSessionEnvironment.CreateAsync(
            configure: child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour();
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour { HoldUntil = answer.Task };
            },
            browserIdlePeriod: ShortPeriod,
            clock: clock);

        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        _ = await NavigateOkAsync(harness.Client, harness.Session!);

        var first = harness.Child;

        await IdleUntilTheCloseIsHeldAsync(clock, first);

        var resumeId = await harness.Client.BeginAsync("tools/call", Call(SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = harness.Session!,
            ["why"] = "the suite resuming a session whose idle close is still waiting",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        }));

        var resumed = harness.Client.AwaitAsync(resumeId, SessionToolSurface.Resume);

        await WaitUntilAsync(
            () => resumed.IsCompleted || harness.Logs.Logged(ReopenWaits),
            "the resume neither answered nor said it was waiting for the close");

        await Assert.That(resumed.IsCompleted).IsFalse()
            .Because("the resume answered while the browser was still closing, so it did not wait for the close");
        await Assert.That(first.HasStopped).IsFalse();
        await Assert.That(first.MethodsReceived).DoesNotContain("notifications/cancelled");
        await Assert.That(rig.SessionChildren.Count).IsEqualTo(1);

        answer.SetResult();

        var response = await resumed;

        await Assert.That((bool?)response.Result?["isError"]).IsNotEqualTo(true).Because(TextOf(response.Result));
        await Assert.That(rig.SessionChildren.Count).IsEqualTo(2);
        await WaitUntilAsync(() => first.HasStopped, StoppedLate);
        await Assert.That(first.MethodsReceived).DoesNotContain("notifications/cancelled");
        await Assert.That(harness.Logs.Logged(UnansweredIdleClose)).IsFalse();

        // The close's row is settled as answered, ahead of the resume's own row.
        var log = await RecordedSession.LogOfAsync(harness.Session!);
        var close = log.Single(row => row.Tool == CloseReasons.LogRowTool);

        await Assert.That(close.Outcome).IsEqualTo(SessionStore.Successful);
        await Assert.That(log.Last(row => row.Tool == SessionToolSurface.Resume).Id).IsGreaterThan(close.Id);
    }

    /// <summary>
    /// An idle close marks the session closed when it begins. A close that comes then waits for the browser as every
    /// other call does, because only the browser's answer says whether a login or a capture is on disk. A browser call is
    /// refused at once, and is promised no tabs before that answer.
    /// </summary>
    /// <param name="confirms">Whether the browser answers in time.</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ACloseThatMeetsAnIdleCloseStillWaitingSaysHowThatOneEnded(bool confirms)
    {
        var clock = new ManualClock();
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var rig = await RigSessionEnvironment.CreateAsync(
            configure: child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour();
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour { HoldUntil = answer.Task };
            },
            browserIdlePeriod: ShortPeriod,
            clock: clock);

        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        _ = await NavigateOkAsync(harness.Client, harness.Session!);

        var child = harness.Child;

        await IdleUntilTheCloseIsHeldAsync(clock, child);

        var meanwhile = await lookAtThePageAsync();
        var closing = CallAsync(harness, SessionToolSurface.Close, new JsonObject
        {
            ["session"] = harness.Session!,
            ["why"] = "the suite closing a session whose idle close is still waiting",
        });

        await WaitUntilAsync(
            () => closing.IsCompleted || harness.Logs.Logged("waits up to 00:01:00 for its browser to finish the close in flight, and then says how that one ended"),
            "the close neither answered nor said it was waiting for the other one");

        var early = closing.IsCompleted;

        if (confirms)
        {
            answer.SetResult();
        }
        else
        {
            clock.Advance(SessionTimes.BrowserCloseCap);
        }

        var closed = await closing.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(early).IsFalse()
            .Because("the close was answered while nobody knew yet whether the browser had closed");
        await Assert.That((bool?)closed["isError"]).IsNotEqualTo(true).Because(TextOf(closed));
        await Assert.That(TextOf(closed)).StartsWith("Nothing was done: this session was already closed. BrowserAI closed this session's browser at ");
        await Assert.That(TextOf(closed).Contains(CloseReasons.NotConfirmed, StringComparison.Ordinal)).IsEqualTo(!confirms).Because(TextOf(closed));
        await Assert.That(child.ToolCallsReceived.Count(static tool => tool == LiveSession.BrowserCloseTool)).IsEqualTo(1);

        await Assert.That(meanwhile).Contains("The browser is still closing. The resume waits for it, and says so when the browser did not confirm that it closed");
        await Assert.That(meanwhile).Contains("Kept after a close that went well: the profile on disk");
        await Assert.That(meanwhile).DoesNotContain(CloseReasons.NotConfirmed);

        // The control: once the close is over, its end is known.
        var after = await lookAtThePageAsync();

        await Assert.That(after).DoesNotContain("The browser is still closing.");
        await Assert.That(after.Contains(" Kept: the profile on disk", StringComparison.Ordinal)).IsEqualTo(confirms).Because(after);
        await Assert.That(after.Contains(CloseReasons.NotConfirmed, StringComparison.Ordinal)).IsEqualTo(!confirms).Because(after);

        _ = answer.TrySetResult();

        async Task<string> lookAtThePageAsync()
        {
            var refused = await CallAsync(harness, "browser_snapshot", new JsonObject
            {
                ["session"] = harness.Session!,
                ["why"] = "the suite asking for the page of a session that was closed for being idle",
            });

            await Assert.That((bool?)refused["isError"]).IsTrue().Because(TextOf(refused));

            return TextOf(refused);
        }
    }

    /// <summary>
    /// BrowserAI can stop while the browser is still closing. What is on disk then is all that the next resume has, so
    /// until the browser has answered it says that nothing confirmed the close.
    /// </summary>
    /// <param name="by">What closes the browser.</param>
    /// <param name="confirms">Whether the browser says that it closed.</param>
    [Test]
    [Arguments("caller", true)]
    [Arguments("caller", false)]
    [Arguments("idle", true)]
    [Arguments("idle", false)]
    [Arguments("shutdown", true)]
    [Arguments("shutdown", false)]
    public async Task UntilTheBrowserHasAnsweredTheRecordSaysThatTheCloseWasNotConfirmed(string by, bool confirms)
    {
        var clock = new ManualClock();
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            configure: child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour();
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour
                {
                    HoldUntil = answer.Task,
                    RawResult = confirms
                        ? """{"content":[{"type":"text","text":"### Result\nNo open tabs."}]}"""
                        : """{"isError":true,"content":[{"type":"text","text":"### Error\nError: the session file could not be written"}]}""",
                };
            },
            opensDefaultSession: false,
            browserIdlePeriod: ShortPeriod,
            clock: clock);

        await using var rig = await SessionHostRig.StartAsync(sessions);

        var client = await rig.ConnectAsync("the client whose browser closes");
        var other = await rig.ConnectAsync("a client that looks meanwhile");
        var path = SessionPath.For(await OpenAsync(client.Client, sessions, $"asked-to-close-{by}"));
        var stopped = SessionPath.For(Path.Combine(sessions.Root, $"as-it-was-left-{by}"));

        _ = await NavigateOkAsync(client.Client, path.FullPath);

        var closing = by switch
        {
            "caller" => client.CallAsync(SessionToolSurface.Close, new JsonObject { ["session"] = path.FullPath, ["why"] = "the suite closing its browser, slowly" }),
            "shutdown" => rig.Host.Sessions.Find(path.FullPath)!.CloseTheBrowserForShutdownAsync(SessionCloseCause.Stopped),
            _ => IdleUntilTheCloseIsHeldAsync(clock, sessions.SessionChildren[0]),
        };

        await WaitUntilAsync(() => sessions.SessionChildren[0].ToolCallsReceived.Contains(LiveSession.BrowserCloseTool), "the browser was never asked to close");

        var asked = (await SessionLock.ReadRecordAsync(path))!.LastClose!;
        var row = (await RecordedSession.LogOfAsync(path))[^1];

        // What a BrowserAI leaves that stops here: the files as they are now, held by nobody.
        SessionFolders.Create(stopped);

        foreach (var name in new[] { SessionLayout.LockFileName, SessionLayout.DataFileName, $"{SessionLayout.DataFileName}-wal" })
        {
            if (File.Exists(Path.Combine(path.FullPath, name)))
            {
                await TestFiles.CopyAsync(Path.Combine(path.FullPath, name), Path.Combine(stopped.FullPath, name));
            }
        }

        // Who looks at it meanwhile is not told of a loss that nobody knows of yet.
        var during = TextOf(await lookAsync());

        answer.SetResult();
        await closing.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(asked.Value.Unconfirmed).IsTrue();
        await Assert.That(row.Outcome).IsEqualTo(SessionStore.InFlight);
        await Assert.That(during).Contains("last recorded close: ");
        await Assert.That(during).DoesNotContain(CloseReasons.NotConfirmed);

        await WaitUntilAsync(() => !rig.Host.Sessions.Find(path.FullPath)!.CloseIsInFlight, "the close was never over");

        var ended = (await SessionLock.ReadRecordAsync(path))!.LastClose!;
        var tool = by is "caller" ? SessionToolSurface.Close : CloseReasons.LogRowTool;
        var settled = await RecordedSession.SettledRowAsync(path.FullPath, tool);

        await Assert.That(ended.Value).IsEqualTo(asked.Value with { Unconfirmed = !confirms });
        await Assert.That(TextOf(await lookAsync()).Contains($"last recorded close: {CloseReasons.Of(ended)}", StringComparison.Ordinal)).IsTrue();

        // The caller's own row is about the call, which did what it could and says the rest in its answer.
        await Assert.That((settled.Outcome, settled.Failure))
            .IsEqualTo(confirms || by is "caller" ? (SessionStore.Successful, (string?)null) : (SessionStore.Failed, CloseReasons.NotConfirmed));

        var resumed = await client.CallAsync(SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = stopped.FullPath,
            ["why"] = "the suite opening what a BrowserAI left that stopped during a close",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(TextOf(resumed));
        await Assert.That(TextOf(resumed)).Contains(CloseReasons.NotConfirmed);

        Task<JsonObject> lookAsync() =>
            other.CallAsync(SessionToolSurface.CatchUp, new JsonObject { ["session"] = path.FullPath, ["why"] = "the suite looking at a session that closes" });
    }

    /// <summary>
    /// A session can be closed by the same client while the call that opens it is still writing. The opening stands
    /// before the close in the record all the same, or the next resume would tell of a BrowserAI that ended. And the call
    /// that opened it does not answer that the session is ready.
    /// </summary>
    [Test]
    public async Task ACloseDuringTheOpeningIsRecordedAfterTheOpening()
    {
        // On a clock of its own no answer turns into `still_running`, however long the resume takes on a busy PC.
        await using var sessions = await RigSessionEnvironment.CreateAsync(opensDefaultSession: false, clock: new ManualClock());
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        // The control: a close that comes when the opening is over says the same, and has met nothing.
        await Assert.That(await CloseWhileItOpensAsync(sessions, rig, SessionPath.For(Path.Combine(sessions.Root, "closed-when-it-was-open")), onceItIsOpen: true)).IsFalse();

        // The opening is held up for half a second only, and on a busy PC that can pass between two closes, or between a
        // close and what it does. Then the same is done with another session.
        var tries = 0;

        await WaitUntilAsync(
            () => CloseWhileItOpensAsync(sessions, rig, SessionPath.For(Path.Combine(sessions.Root, $"closed-while-it-opens-{++tries}"))),
            "no close met a session that was still opening");

        await OutputLine.SayAsync($"A close met a session that was still opening at try {tries.ToString(CultureInfo.InvariantCulture)}.");
    }

    /// <summary>Resumes a session and closes it meanwhile. Answers whether a close met it while it opened.</summary>
    private static async Task<bool> CloseWhileItOpensAsync(RigSessionEnvironment sessions, McpTestHarness rig, SessionPath path, bool onceItIsOpen = false)
    {
        var index = new SessionIndex(sessions.Environment.Paths, NullLogger.Instance);
        int resumeId;

        SessionFolders.Create(path);
        await (await SessionLock.TryAcquireAsync(
            path,
            new SessionLockRequest { Browser = ProvisionedBrowsers.Chromium, Purpose = "a session the suite put there" },
            NullLogger.Instance)).Acquired!.DisposeAsync();
        await index.RecordUntilKnownAsync(path);

        // Whoever has the entry open holds up the opening, which writes it once the session can be called.
        await using (var entry = new FileStream(Path.Combine(index.Root, path.IndexKey), FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous))
        {
            resumeId = await rig.Client.BeginAsync("tools/call", Call(SessionToolSurface.Resume, new JsonObject
            {
                ["directory"] = path.FullPath,
                ["why"] = "the suite opening a session that is closed meanwhile",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            }));

            if (onceItIsOpen)
            {
                await rig.Client.ReadUntilAsync(() => AnswerTo(rig.Client, resumeId) is not null);
            }

            string said;

            do
            {
                said = TextOf(await CallAsync(rig, SessionToolSurface.Close, new JsonObject { ["session"] = path.FullPath, ["why"] = "the suite closing it while it opens" }));
            }
            while (!string.Equals(said, SessionAnswers.ClosedWithNoBrowserUp, StringComparison.Ordinal) && AnswerTo(rig.Client, resumeId) is null);

            // A session that is open says the same. So the resume may not have been answered before the close was.
            if (!string.Equals(said, SessionAnswers.ClosedWithNoBrowserUp, StringComparison.Ordinal) || AnswerTo(rig.Client, resumeId) is not null)
            {
                return false;
            }
        }

        await rig.Client.ReadUntilAsync(() => AnswerTo(rig.Client, resumeId) is not null);

        var resumed = AnswerTo(rig.Client, resumeId)!["result"]?.AsObject();

        // The opening looks once more at the session before it answers. A close after that look can be answered first all
        // the same, and it met a session that was open. An opening that does not look says this every time.
        if ((bool?)resumed?["isError"] is not true && TextOf(resumed).Contains("Session ready. ", StringComparison.Ordinal))
        {
            return false;
        }

        await Assert.That((bool?)resumed?["isError"]).IsTrue();
        await Assert.That(TextOf(resumed)).StartsWith($"The session at '{path.FullPath}' was opened, and it was closed again before this call was answered, so no browser is open in it. ");
        await Assert.That(TextOf(resumed)).Contains("the suite closing it while it opens");

        // Every browser call is refused until the next resume, so nothing is said of the first one.
        await Assert.That(TextOf(resumed)).DoesNotContain(SessionAnswers.WhatTheFirstBrowserCallReopens);
        await Assert.That(TextOf(resumed)).DoesNotContain("Session ready");

        var record = (await SessionLock.ReadRecordAsync(path))!;

        // A record without the opening has the close last in either order.
        await Assert.That(record.OpenedHistory.Count).IsEqualTo(1);
        await Assert.That(record.LastClose!.Value.Cause).IsEqualTo(SessionCloseCause.Caller);

        return true;
    }

    /// <summary>The caller's own close is answered as a clean close, although a resume is waiting behind it.</summary>
    [Test]
    public async Task AResumeThatMeetsTheCallersOwnCloseStillWaitingWaitsForItAndThenReopens()
    {
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour();
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour
                {
                    HoldUntil = answer.Task,
                    RawResult = """{"content":[{"type":"text","text":"### Result\nNo open tabs. Navigate to a URL to create one."}]}""",
                };
            },
            opensDefaultSession: false,
            clock: new ManualClock());

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await OpenAsync(rig.Client, sessions, "callers-close-then-resume");

        _ = await NavigateOkAsync(rig.Client, directory);

        var closeId = await rig.Client.BeginAsync("tools/call", Call(SessionToolSurface.Close, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite closing its browser, slowly",
        }));

        var first = sessions.SessionChildren[0];

        await WaitUntilAsync(
            () => first.ToolCallsReceived.Contains(LiveSession.BrowserCloseTool),
            "the caller's close never reached the child");

        var resumeId = await rig.Client.BeginAsync("tools/call", Call(SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite resuming while its own close is still being answered",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        }));

        var resumed = rig.Client.AwaitAsync(resumeId, SessionToolSurface.Resume);

        await WaitUntilAsync(
            () => resumed.IsCompleted || rig.Logs.Logged(ReopenWaits),
            "the resume neither answered nor said it was waiting for the close");

        await Assert.That(resumed.IsCompleted).IsFalse()
            .Because("the resume answered while the caller's close was still being answered, so it did not wait for it");
        await Assert.That(first.HasStopped).IsFalse();

        answer.SetResult();

        var response = await resumed;

        await Assert.That((bool?)response.Result?["isError"]).IsNotEqualTo(true).Because(TextOf(response.Result));
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(2);

        // The caller's close was answered as the clean close it was, and not by its child's end.
        await rig.Client.ReadUntilAsync(() => AnswerTo(rig.Client, closeId) is not null);

        var closed = AnswerTo(rig.Client, closeId)!;

        await Assert.That(closed["error"]).IsNull();
        await Assert.That((bool?)closed["result"]?["isError"]).IsNotEqualTo(true);
        await Assert.That(TextOf(closed["result"]?.AsObject())).IsEqualTo(SessionAnswers.ClosedByTheAgent);
    }

    /// <summary>
    /// The caller's cancellation does not reach the child, which could stop the close it is running, and the
    /// child is ended only after the browser has answered.
    /// </summary>
    [Test]
    public async Task ACallerThatStopsWaitingForItsOwnCloseLeavesTheCloseToFinish()
    {
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour();
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour { HoldUntil = answer.Task };
            },
            opensDefaultSession: false,
            clock: new ManualClock());

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await OpenAsync(rig.Client, sessions, "caller-left-its-close");

        _ = await NavigateOkAsync(rig.Client, directory);

        var closeId = await rig.Client.BeginAsync("tools/call", Call(SessionToolSurface.Close, new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite closing its browser and then giving up on the answer",
        }));

        var first = sessions.SessionChildren[0];

        await WaitUntilAsync(
            () => first.ToolCallsReceived.Contains(LiveSession.BrowserCloseTool),
            "the caller's close never reached the child");

        await rig.Client.NotifyAsync("notifications/cancelled", new JsonObject
        {
            ["requestId"] = closeId,
            ["reason"] = "the suite's caller stopped waiting",
        });

        await WaitUntilAsync(
            () => rig.Logs.Logged(CallerLeft) || first.HasStopped || first.MethodsReceived.Contains("notifications/cancelled"),
            "the caller's cancellation of its close changed nothing anybody could see");

        await Assert.That(first.MethodsReceived).DoesNotContain("notifications/cancelled")
            .Because("the caller's cancellation reached the child, which may stop the close it is running");
        await Assert.That(first.HasStopped).IsFalse()
            .Because("the child was ended while its browser was still closing");

        answer.SetResult();

        await WaitUntilAsync(() => first.HasStopped, "the child was never ended once its close had been answered");

        // The session is closed as after any close of the caller's.
        var refused = await rig.Client.RoundTripAsync("tools/call", Call("browser_navigate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite calling after a close it stopped waiting for",
            ["url"] = "data:text/html,<h1>ok</h1>",
        }));

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(TextOf(refused)).Contains(SessionToolSurface.Resume);
    }

    [Test]
    public async Task AShutdownThatMeetsAnIdleCloseStillWaitingLetsItFinish()
    {
        var clock = new ManualClock();
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var rig = await RigSessionEnvironment.CreateAsync(
            configure: child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour();
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour { HoldUntil = answer.Task };
            },
            browserIdlePeriod: ShortPeriod,
            clock: clock);

        var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        try
        {
            _ = await NavigateOkAsync(harness.Client, harness.Session!);

            var first = harness.Child;

            await IdleUntilTheCloseIsHeldAsync(clock, first);

            var shuttingDown = harness.Host.DisposeAsync().AsTask();

            await WaitUntilAsync(
                () => shuttingDown.IsCompleted || harness.Logs.Logged(TeardownWaits),
                "the shutdown neither ended nor said it was waiting for the close");

            await Assert.That(shuttingDown.IsCompleted).IsFalse()
                .Because("the shutdown ended while the browser was still closing, so it did not wait for the close");
            await Assert.That(first.HasStopped).IsFalse();
            await Assert.That(first.MethodsReceived).DoesNotContain("notifications/cancelled");

            answer.SetResult();

            await shuttingDown.WaitAsync(TestDefaults.InProcessHang);

            await WaitUntilAsync(() => first.HasStopped, StoppedLate);
            await Assert.That(first.MethodsReceived).DoesNotContain("notifications/cancelled");
            await Assert.That(harness.Logs.Logged(UnansweredIdleClose)).IsFalse();
        }
        finally
        {
            await harness.DisposeAsync();
        }
    }

    /// <summary>
    /// The idle close writes why it closes into the record before it asks the browser to close. A shutdown in
    /// between meets a session that is closed already, and still waits for the browser to be asked.
    /// </summary>
    [Test]
    public async Task AShutdownThatMeetsAnIdleCloseThatIsStillWritingItsReasonLetsTheBrowserClose()
    {
        var clock = new ManualClock();

        await using var sessions = await HostSessionsAsync(Task.CompletedTask, clock);
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var client = await rig.ConnectAsync("a client whose session closes as BrowserAI stops");
        var directory = await OpenAsync(client.Client, sessions, "closing-and-still-writing-why");

        _ = await NavigateOkAsync(client.Client, directory);

        // The row of that call is settled after its answer. The test's own write below is refused while BrowserAI writes.
        _ = await RecordedSession.SettledRowAsync(directory, "browser_navigate");

        var child = sessions.SessionChildren.Single();
        var live = rig.Host.Sessions.Find(directory)!;
        Task shuttingDown;

        using (var writer = SqliteDatabase.OpenForWriting(SessionPath.For(directory).DataFile))
        {
            // The close's reason waits for this.
            writer.Execute("BEGIN IMMEDIATE;");

            await WaitUntilAsync(
                () =>
                {
                    clock.Advance(ShortPeriod);
                    return live.Closed is not null;
                },
                "the idle close never began, however far the clock was moved");

            await Assert.That(child.ToolCallsReceived).DoesNotContain(LiveSession.BrowserCloseTool)
                .Because("the reason was not waiting, so the test is not in the moment it is about");

            shuttingDown = rig.Host.Sessions.CloseEverySessionAsync(SessionCloseCause.Stopped);

            await WaitUntilAsync(
                () => child.HasStopped || rig.Logs.Logged(TeardownWaits),
                "the shutdown neither ended the child nor said it was waiting for the close");

            await Assert.That(child.HasStopped).IsFalse()
                .Because("the child was ended before its browser had been asked to close");

            writer.Execute("COMMIT;");
        }

        await shuttingDown.WaitAsync(TestDefaults.InProcessHang);
        await WaitUntilAsync(() => child.HasStopped, StoppedLate);
        await Assert.That(child.ToolCallsReceived).Contains(LiveSession.BrowserCloseTool);
    }

    /// <summary>
    /// Two can close every session at once: a second "Install now", or the end of BrowserAI during an install. The second
    /// one waits for the sessions that the first one closes, because the process ends after it and every browser with it.
    /// </summary>
    /// <param name="installs">Whether the second one is an update, and not the end of BrowserAI.</param>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task WhoClosesEverySessionNextWaitsForTheOnesThatAreClosing(bool installs)
    {
        await using var sessions = await HostSessionsAsync(Task.CompletedTask, new ManualClock());
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var client = await rig.ConnectAsync("a client whose session closes for an update");
        var directory = await OpenAsync(client.Client, sessions, "closing-for-an-update");

        _ = await NavigateOkAsync(client.Client, directory);
        _ = await RecordedSession.SettledRowAsync(directory, "browser_navigate");

        var child = sessions.SessionChildren.Single();
        Task first;
        Task next;

        using (var writer = SqliteDatabase.OpenForWriting(SessionPath.For(directory).DataFile))
        {
            // The close's reason waits for this.
            writer.Execute("BEGIN IMMEDIATE;");

            first = rig.Host.Sessions.CloseEverySessionAsync(SessionCloseCause.Updating);

            await Assert.That(rig.Host.Sessions.HeldCount).IsEqualTo(0);

            // The page and the updater still see it, as one that closes.
            var listed = rig.Host.Sessions.Countdowns().Single();

            await Assert.That(listed.Directory).IsEqualTo(directory);
            await Assert.That(listed.Closing).IsTrue();
            await Assert.That(listed.BrowserIsOpen).IsTrue();

            next = installs
                ? new Background.BackgroundSessions(rig.Host).CloseAllAsync(CancellationToken.None)
                : rig.Host.Sessions.DisposeAsync().AsTask();

            await Assert.That(next.IsCompleted).IsFalse().Because("the browser has not even been asked to close");
            await Assert.That(child.ToolCallsReceived).DoesNotContain(LiveSession.BrowserCloseTool);

            writer.Execute("COMMIT;");
        }

        await next.WaitAsync(TestDefaults.InProcessHang);
        await Assert.That(child.ToolCallsReceived).Contains(LiveSession.BrowserCloseTool);
        await Assert.That(rig.Host.Sessions.Countdowns()).IsEmpty();
        await first.WaitAsync(TestDefaults.InProcessHang);
    }

    /// <summary>
    /// "Install now" ends every client and takes every session, and an init or a resume that was under way goes on without
    /// its client. The session it would publish then is not closed by anybody, and its browser would run beside the
    /// installer. So it is not published, the install waits until everything it started has gone, and sessions open again
    /// when the install is called off.
    /// </summary>
    /// <param name="tool">What opens the session.</param>
    /// <param name="closesFirst">Whether the session that was open has closed before the opening goes on.</param>
    [Test]
    [Arguments(SessionToolSurface.Init, false)]
    [Arguments(SessionToolSurface.Init, true)]
    [Arguments(SessionToolSurface.Resume, false)]
    [Arguments(SessionToolSurface.Resume, true)]
    public async Task AnInstallLetsNoOpeningThatWasUnderWayPublishItsSessionAndWaitsForIt(string tool, bool closesFirst)
    {
        var hasClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var underWay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holds = false;

        await using var sessions = await HostSessionsAsync(hasClosed.Task, new ManualClock());
        await using var rig = await SessionHostRig.StartAsync(sessions, environment => environment with
        {
            ConnectChild = async (options, loggers, prefix, relay, cancellationToken) =>
            {
                var server = await environment.ConnectChild(options, loggers, prefix, relay, cancellationToken);

                if (Volatile.Read(ref holds))
                {
                    _ = underWay.TrySetResult();
                    await goOn.Task;
                }

                return server;
            },
        });

        var client = await rig.ConnectAsync("a client whose sessions close for an update");
        var other = await rig.ConnectAsync("a client that opens a session during an update");
        var closing = await OpenAsync(client.Client, sessions, "closes-for-an-update");
        var opening = SessionPath.For(Path.Combine(sessions.Root, "opens-during-an-update")).FullPath;

        _ = await NavigateOkAsync(client.Client, closing);

        if (tool is SessionToolSurface.Resume)
        {
            _ = await OpenAsync(client.Client, sessions, Path.GetFileName(opening));
            _ = await client.CallAsync(SessionToolSurface.Close, new JsonObject { ["session"] = opening, ["why"] = "the suite closing it, so that a resume opens it" });
        }

        Volatile.Write(ref holds, true);

        var call = client.CallAsync(tool, OpeningOf(tool, opening));

        try
        {
            await underWay.Task.WaitAsync(TestDefaults.InProcessHang);

            var background = new Background.BackgroundSessions(rig.Host);
            var install = background.CloseAllAsync(CancellationToken.None);

            await Assert.That(rig.Host.Sessions.HeldCount).IsEqualTo(0);

            // One that begins now makes nothing.
            var late = SessionPath.For(Path.Combine(sessions.Root, "begins-during-an-update")).FullPath;
            var refused = await other.CallAsync(SessionToolSurface.Init, OpeningOf(SessionToolSurface.Init, late));

            await Assert.That(TextOf(refused)).IsEqualTo(SessionErrors.NotOpenedForAnUpdate(SessionToolSurface.Init, late));
            await Assert.That(File.Exists(SessionPath.For(late).DataFile)).IsFalse();

            if (closesFirst)
            {
                _ = hasClosed.TrySetResult();
                await WaitUntilAsync(() => rig.Host.Sessions.Countdowns().Count is 0, "the open session did not close");
                await Assert.That(install.IsCompleted).IsFalse().Because("the opening still runs a browser server");
            }

            _ = goOn.TrySetResult();

            var answer = await call;

            await Assert.That(TextOf(answer)).IsEqualTo(SessionErrors.NotOpenedForAnUpdate(SessionToolSurface.Resume, opening));
            await Assert.That((bool?)answer["isError"]).IsTrue();
            await Assert.That(rig.Host.Sessions.HeldCount).IsEqualTo(0);
            await WaitUntilAsync(() => sessions.SessionChildren[^1].HasStopped, StoppedLate);
            await Assert.That((await RecordedSession.SettledRowAsync(opening, tool)).Outcome).IsEqualTo(SessionStore.Failed);

            if (!closesFirst)
            {
                await Assert.That(install.IsCompleted).IsFalse().Because("the open session is still closing");
                _ = hasClosed.TrySetResult();
            }

            await install.WaitAsync(TestDefaults.InProcessHang);

            // The install was called off.
            background.OpenAgain();

            var listed = string.Empty;

            // A virus scanner can have the session's entry open for a moment. The answer says so then, and asks for another call.
            await WaitUntilAsync(
                async () =>
                {
                    listed = TextOf(await client.CallAsync(SessionToolSurface.List, new JsonObject { ["directory"] = sessions.Root }));

                    return listed.Contains(opening, StringComparison.Ordinal) || !listed.Contains("of its own list of sessions just now", StringComparison.Ordinal);
                },
                "the list of sessions stayed incomplete, without the session that is looked for");

            await Assert.That(listed).Contains(opening).Because("the folder holds a session, and an agent has to find it");

            var opened = await client.CallAsync(SessionToolSurface.Resume, OpeningOf(SessionToolSurface.Resume, opening));

            await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));
            await Assert.That(TextOf(opened)).Contains("to install an update");
            await Assert.That(rig.Host.Sessions.HeldCount).IsEqualTo(1);
        }
        finally
        {
            // So that a failure above does not leave the rig waiting for either.
            _ = goOn.TrySetResult();
            _ = hasClosed.TrySetResult();
        }
    }

    /// <summary>
    /// An update waits for an open browser until its session has decided what its idle countdown comes to. The updater is
    /// told once the browser has closed, and until then the session is listed as one that closes.
    /// </summary>
    [Test]
    public async Task TheUpdaterIsToldOnceAnIdleCloseIsOver()
    {
        var clock = new ManualClock();
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await HostSessionsAsync(answer.Task, clock);
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var listedWhenTold = new ConcurrentQueue<int>();

        rig.Host.Sessions.WhenAnIdleCountdownIsOver = () => listedWhenTold.Enqueue(rig.Host.Sessions.Countdowns().Count);

        var client = await rig.ConnectAsync("a client whose session goes idle");
        var directory = await OpenAsync(client.Client, sessions, "idle-while-an-update-waits");

        _ = await NavigateOkAsync(client.Client, directory);
        await IdleUntilTheCloseIsHeldAsync(clock, sessions.SessionChildren.Single());

        await Assert.That(rig.Host.Sessions.Countdowns().Single().Closing).IsTrue();
        await Assert.That(listedWhenTold.Contains(0)).IsFalse();

        answer.SetResult();

        await WaitUntilAsync(() => listedWhenTold.Contains(0), "nothing told the updater that the browser had closed");
    }

    /// <summary>
    /// A browser can crash as BrowserAI begins to close it. Then nobody knows what it had written to disk, and every
    /// close says so: the answer, its row and the record.
    /// </summary>
    /// <param name="cause">Which close it is.</param>
    /// <param name="before">Whether the browser ends just before the close, when its end has not been heard yet, and not while the close writes down why it closes.</param>
    [Test]
    [Arguments(SessionCloseCause.Caller, false)]
    [Arguments(SessionCloseCause.Caller, true)]
    [Arguments(SessionCloseCause.Idle, false)]
    [Arguments(SessionCloseCause.Stopped, false)]
    [Arguments(SessionCloseCause.Stopped, true)]
    public async Task ABrowserThatEndsAsItIsClosedIsNotSaidToHaveClosedWell(SessionCloseCause cause, bool before)
    {
        const int Crashed = -1073741819;

        var clock = new ManualClock();
        LiveSession? live = null;

        await using var sessions = await HostSessionsAsync(Task.CompletedTask, clock);
        await using var rig = await SessionHostRig.StartAsync(sessions, environment =>
        {
            var isOpen = environment.BrowserIsOpen;

            return environment with
            {
                BrowserIsOpen = connection =>
                {
                    var up = isOpen(connection);

                    // The first question the close asks is answered with yes, and the browser is gone at the next one.
                    // The idle close asks it before it marks the session closed, so the end is not heard before that.
                    if (up && !before && live is not null && (cause is SessionCloseCause.Idle || live.Closed is not null))
                    {
                        sessions.SessionChildren.Single().CloseTheWindow(Crashed, tellTheWatch: live.Closed is not null);
                    }

                    return up;
                },
            };
        });

        var client = await rig.ConnectAsync("a client whose browser crashes as it closes");
        var directory = await OpenAsync(client.Client, sessions, "crashes-as-it-closes");

        _ = await NavigateOkAsync(client.Client, directory);

        var child = sessions.SessionChildren.Single();

        live = rig.Host.Sessions.Find(directory)!;

        if (before)
        {
            child.CloseTheWindow(Crashed, tellTheWatch: false);
        }

        switch (cause)
        {
            case SessionCloseCause.Caller:
                var closed = await client.CallAsync(SessionToolSurface.Close, new JsonObject
                {
                    ["session"] = directory,
                    ["why"] = "the suite closing a browser that crashes meanwhile",
                });

                await Assert.That(TextOf(closed)).IsEqualTo(SessionAnswers.ClosedWhenTheServerEnded);
                break;

            case SessionCloseCause.Idle:
                await WaitUntilAsync(
                    () =>
                    {
                        clock.Advance(ShortPeriod);
                        return live.Closed is not null;
                    },
                    "the idle close never began, however far the clock was moved");
                await live.WaitForTheCloseInFlightAsync().WaitAsync(TestDefaults.InProcessHang);
                break;

            default:
                await rig.Host.Sessions.CloseEverySessionAsync(cause);
                break;
        }

        // Asked of a browser server without a browser, it would start one.
        await Assert.That(child.ToolCallsReceived).DoesNotContain(LiveSession.BrowserCloseTool);
        await Assert.That((live.Closed!.Cause, live.Closed.Unconfirmed)).IsEqualTo((cause, true));

        var last = (await SessionLock.ReadRecordAsync(SessionPath.For(directory)))!.ClosedHistory[^1].Value;

        await Assert.That((last.Cause, last.Unconfirmed)).IsEqualTo((cause, true));

        // The agent's close has a row of its own, which says that the session was closed.
        if (cause is not SessionCloseCause.Caller)
        {
            var row = await RecordedSession.SettledRowAsync(directory, CloseReasons.LogRowTool);

            await Assert.That((row.Outcome, row.Failure)).IsEqualTo((SessionStore.Failed, CloseReasons.NotConfirmed));
        }
    }

    /// <summary>
    /// A resume with other settings closes the browser before it opens it again. When its caller stops waiting for that
    /// close, the session's log still has the call, because it is what closed the browser.
    /// </summary>
    [Test]
    public async Task AResumeItsCallerStopsWaitingForWhileItClosesForOtherSettingsIsInTheLog()
    {
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await HostSessionsAsync(answer.Task, new ManualClock());
        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await OpenAsync(rig.Client, sessions, "caller-left-the-switch");

        _ = await NavigateOkAsync(rig.Client, directory);

        JsonObject withATranscript() => Call(SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite asking for a transcript and leaving",
            ["headed"] = false,
            ["transcript"] = true,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        var held = await rig.Client.RoundTripAsync("tools/call", withATranscript());

        await Assert.That((bool?)held["isError"]).IsTrue().Because(TextOf(held));

        var resumeId = await rig.Client.BeginAsync("tools/call", withATranscript());
        var child = sessions.SessionChildren.Single();

        await WaitUntilAsync(() => child.ToolCallsReceived.Contains(LiveSession.BrowserCloseTool), "the resume never closed the browser for its settings");
        await rig.Client.NotifyAsync("notifications/cancelled", new JsonObject { ["requestId"] = resumeId, ["reason"] = "the suite's caller stopped waiting" });
        await WaitUntilAsync(() => rig.Logs.Logged(CallerLeft), "the caller's cancellation of its resume changed nothing anybody could see");

        answer.SetResult();
        await WaitUntilAsync(() => child.HasStopped, "the child was never ended once its close had been answered");

        // The resume writes its row in its own time, because its caller has gone and no answer waits for it.
        IReadOnlyList<SessionLogRow> rows = [];

        await WaitUntilAsync(
            async () =>
            {
                rows = [.. (await RecordedSession.LogOfAsync(directory)).Where(static entry => entry.Tool is SessionToolSurface.Resume)];
                return rows.Count > 1 && rows.All(static entry => entry.Outcome is not SessionStore.InFlight);
            },
            "the resume that its caller left never got a row with an outcome");

        await Assert.That(rows.Select(static entry => entry.Outcome)).IsEquivalentTo([SessionStore.HeldBack, SessionStore.Failed]);
        await Assert.That(rows[^1].Failure).IsEqualTo("The caller stopped waiting before the close was over. The close went on, and the session's browser server was ended once it was.");
    }

    /// <summary>
    /// The process ends when its shutdown has returned, so the shutdown also waits for a session that another
    /// part of BrowserAI is letting go.
    /// </summary>
    [Test]
    public async Task AShutdownWaitsForASessionThatIsBeingLetGo()
    {
        var clock = new ManualClock();
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await HostSessionsAsync(answer.Task, clock);
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var going = await rig.ConnectAsync("the client that goes during the close");
        var directory = await OpenAsync(going.Client, sessions, "let-go-during-a-shutdown");

        _ = await NavigateOkAsync(going.Client, directory);

        var child = sessions.SessionChildren.Single();

        await IdleUntilTheCloseIsHeldAsync(clock, child);

        var ending = going.EndAsync();

        await WaitUntilAsync(() => rig.Logs.Logged(TeardownWaits), "the release never said that it was waiting for the close");

        var shuttingDown = rig.Host.Sessions.CloseEverySessionAsync(SessionCloseCause.Stopped);

        await Task.Delay(TimeSpan.FromMilliseconds(500));

        var returnedEarly = shuttingDown.IsCompleted;

        answer.SetResult();

        await shuttingDown.WaitAsync(TestDefaults.InProcessHang);
        await ending.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(returnedEarly).IsFalse()
            .Because("the shutdown returned while the browser of a session that is let go was still closing");
        await WaitUntilAsync(() => child.HasStopped, StoppedLate);
        await Assert.That(child.MethodsReceived).DoesNotContain("notifications/cancelled");
    }

    /// <summary>
    /// The browser writes the network capture as it closes, so one that has to be ended leaves none. No caller is
    /// there to be told, so the log says it, and only for a run that captures.
    /// </summary>
    [Test]
    public async Task ACloseNoCallerMadeSaysInTheLogThatTheRunsCaptureIsLost()
    {
        foreach (var capture in new[] { false, true })
        {
            await UnansweredAsync(atShutdown: false, capture);
            await UnansweredAsync(atShutdown: true, capture);
        }
    }

    /// <summary>One close of <see cref="ACloseNoCallerMadeSaysInTheLogThatTheRunsCaptureIsLost"/>, which its browser never answers.</summary>
    /// <param name="atShutdown">Whether the background's end closes it, and not the idle time.</param>
    /// <param name="capture">Whether the run captures the network.</param>
    private static async Task UnansweredAsync(bool atShutdown, bool capture)
    {
        var clock = new ManualClock();
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await HostSessionsAsync(never.Task, clock);
        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = Path.Combine(sessions.Root, "never-answers-its-close");

        var opened = await harness.Client.RoundTripAsync("tools/call", Call(SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session whose browser never answers its close",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = capture,
            ["idleMinutes"] = 10,
        }));

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));
        _ = await NavigateOkAsync(harness.Client, directory);

        var child = sessions.SessionChildren.Single();
        var shuttingDown = Task.CompletedTask;

        if (atShutdown)
        {
            shuttingDown = harness.Host.DisposeAsync().AsTask();

            await WaitUntilAsync(() => child.ToolCallsReceived.Contains(LiveSession.BrowserCloseTool), "the shutdown never asked the browser to close");
        }
        else
        {
            await IdleUntilTheCloseIsHeldAsync(clock, child);
        }

        clock.Advance(SessionTimes.BrowserCloseCap);

        await WaitUntilAsync(() => child.HasStopped, StoppedLate);
        await shuttingDown.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(harness.Logs.Logged(atShutdown ? UnansweredCloseAtShutdown : UnansweredIdleClose)).IsTrue();
        await Assert.That(harness.Logs.Logged(SessionAnswers.TheCaptureIsLost)).IsEqualTo(capture);
    }

    /// <summary>A destroy deletes the profile the close would save, so its caller does not wait for that close.</summary>
    [Test]
    public async Task ADestroyThatMeetsAnIdleCloseStillWaitingCutsItShort()
    {
        var clock = new ManualClock();
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var rig = await RigSessionEnvironment.CreateAsync(
            configure: child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour();
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour { HoldUntil = never.Task };
            },
            browserIdlePeriod: ShortPeriod,
            clock: clock);

        await using var harness = await McpTestHarness.ThroughTheProxyAsync(sessions: rig);

        _ = await NavigateOkAsync(harness.Client, harness.Session!);

        var first = harness.Child;

        await IdleUntilTheCloseIsHeldAsync(clock, first);

        var destroyed = await harness.Client.RoundTripAsync("tools/call", Call(SessionToolSurface.Destroy, new JsonObject
        {
            ["directory"] = harness.Session!,
            ["why"] = "the suite destroying a session whose idle close is still waiting",
        }));

        await Assert.That(TextOf(destroyed)).Contains("Destroyed the session");
        await WaitUntilAsync(() => first.HasStopped, StoppedLate);
        await Assert.That(first.MethodsReceived).Contains("notifications/cancelled");
        await Assert.That(harness.Logs.Logged(CutShort)).IsTrue();
        await Assert.That(harness.Logs.Logged(UnansweredIdleClose)).IsFalse();
    }

    /// <summary>
    /// A session whose client went is kept while its browser is up. While that browser closes, the next client's
    /// call is refused and its resume waits.
    /// </summary>
    [Test]
    public async Task InTheHostAKeptSessionsIdleCloseIsNotCutShortByTheNextClient()
    {
        var clock = new ManualClock();
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await HostSessionsAsync(answer.Task, clock);
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var gone = await rig.ConnectAsync("the client before its restart");
        var directory = await OpenAsync(gone.Client, sessions, "kept-then-idle-closed");

        _ = await NavigateOkAsync(gone.Client, directory);

        var child = sessions.SessionChildren.Single();

        await gone.EndAsync();

        await Assert.That(rig.Host.Sessions.Find(directory)).IsNotNull()
            .Because("a session whose client went with its browser up is kept");

        await IdleUntilTheCloseIsHeldAsync(clock, child);

        var next = await rig.ConnectAsync("the same client after its restart");

        var refused = await next.CallAsync("browser_snapshot", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite's client after a restart, meeting a session that is closing",
        });

        await Assert.That((bool?)refused["isError"]).IsTrue();
        await Assert.That(TextOf(refused)).Contains(SessionToolSurface.Resume);
        await Assert.That(child.ToolCallsReceived).DoesNotContain("browser_snapshot");
        await Assert.That(child.HasStopped).IsFalse();
        await Assert.That(child.MethodsReceived).DoesNotContain("notifications/cancelled");

        var resumeId = await next.Client.BeginAsync("tools/call", Call(SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite's client resuming the session it found closing",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        }));

        var resumed = next.Client.AwaitAsync(resumeId, SessionToolSurface.Resume);

        await WaitUntilAsync(
            () => resumed.IsCompleted || rig.Logs.Logged(ReopenWaits),
            "the resume neither answered nor said it was waiting for the close");

        await Assert.That(resumed.IsCompleted).IsFalse()
            .Because("the resume answered while the kept session's browser was still closing");
        await Assert.That(child.HasStopped).IsFalse();

        answer.SetResult();

        var response = await resumed;

        await Assert.That((bool?)response.Result?["isError"]).IsNotEqualTo(true).Because(TextOf(response.Result));
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(2);
        await WaitUntilAsync(() => child.HasStopped, StoppedLate);
        await Assert.That(child.MethodsReceived).DoesNotContain("notifications/cancelled");
        await Assert.That(rig.Host.Sessions.Find(directory)!.AttachedTo).IsEqualTo(next.Proxy.Connection);
    }

    [Test]
    public async Task InTheHostAResumeThatTakesOverAClosingSessionWaitsAndDoesNotSayItWasKept()
    {
        var clock = new ManualClock();
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await HostSessionsAsync(answer.Task, clock);
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var gone = await rig.ConnectAsync("the client before its restart");
        var directory = await OpenAsync(gone.Client, sessions, "taken-over-while-closing");

        _ = await NavigateOkAsync(gone.Client, directory);

        var child = sessions.SessionChildren.Single();

        await gone.EndAsync();
        await IdleUntilTheCloseIsHeldAsync(clock, child);

        var next = await rig.ConnectAsync("the same client after its restart");

        var resumeId = await next.Client.BeginAsync("tools/call", Call(SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite's client resuming, its first call after the restart",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        }));

        var resumed = next.Client.AwaitAsync(resumeId, SessionToolSurface.Resume);

        await WaitUntilAsync(
            () => resumed.IsCompleted || rig.Logs.Logged(ReopenWaits),
            "the resume neither answered nor said it was waiting for the close");

        await Assert.That(resumed.IsCompleted).IsFalse()
            .Because("the resume took the closing session over and answered before its browser had finished closing");

        answer.SetResult();

        var response = await resumed;
        var text = TextOf(response.Result);

        await Assert.That((bool?)response.Result?["isError"]).IsNotEqualTo(true).Because(text);
        await Assert.That(text).DoesNotContain(SessionAnswers.KeptWhileItsClientWasAway);
        await Assert.That(text).Contains("BrowserAI closed this session's browser at");
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(2);
        await Assert.That(rig.Host.Sessions.Find(directory)!.AttachedTo).IsEqualTo(next.Proxy.Connection);
    }

    [Test]
    public async Task InTheHostAClientThatGoesDuringItsSessionsIdleCloseLeavesTheCloseToFinish()
    {
        var clock = new ManualClock();
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await HostSessionsAsync(answer.Task, clock);
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var going = await rig.ConnectAsync("the client that goes during the close");
        var directory = await OpenAsync(going.Client, sessions, "released-while-closing");

        _ = await NavigateOkAsync(going.Client, directory);

        var child = sessions.SessionChildren.Single();

        await IdleUntilTheCloseIsHeldAsync(clock, child);

        var ending = going.EndAsync();

        await WaitUntilAsync(
            () => ending.IsCompleted || rig.Logs.Logged(TeardownWaits),
            "the client's end neither let the session go nor said it was waiting for the close");

        await Assert.That(child.HasStopped).IsFalse()
            .Because("the session was let go with its browser still closing");
        await Assert.That(child.MethodsReceived).DoesNotContain("notifications/cancelled");

        answer.SetResult();

        await ending.WaitAsync(TestDefaults.InProcessHang);

        await WaitUntilAsync(
            () => rig.Host.Sessions.Find(directory) is null && child.HasStopped,
            "the session was not let go once its close had been answered");

        await Assert.That(child.MethodsReceived).DoesNotContain("notifications/cancelled");

        var next = await rig.ConnectAsync("the next client");

        var resumed = await next.CallAsync("browserai_resume", new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite's next client resuming the session that was let go",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await Assert.That((bool?)resumed["isError"]).IsNotEqualTo(true).Because(TextOf(resumed));
        await Assert.That(sessions.SessionChildren.Count).IsEqualTo(2);
    }

    /// <summary>
    /// A destroy that another session in the folder stops deletes nothing, so the close that is under way has a profile
    /// to save and gets to its end.
    /// </summary>
    [Test]
    public async Task InTheHostADestroyThatIsRefusedLeavesTheCloseToFinish()
    {
        var clock = new ManualClock();
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sessions = await HostSessionsAsync(answer.Task, clock);
        await using var rig = await SessionHostRig.StartAsync(sessions);

        var going = await rig.ConnectAsync("the client that goes during the close");
        var next = await rig.ConnectAsync("the client that asks for the destroy");
        var directory = await OpenAsync(going.Client, sessions, "refused-while-closing");
        var inner = SessionPath.For(Directory.CreateDirectory(Path.Combine(directory, "work", "inner")).FullName);

        // Without a profile, so that the look reads its record, which leaves a file beside it that the test sees.
        await (await SessionLock.TryAcquireAsync(
            inner,
            new SessionLockRequest { Browser = ProvisionedBrowsers.Chromium, Purpose = "a session in another" },
            NullLogger.Instance)).Acquired!.DisposeAsync();

        _ = await NavigateOkAsync(going.Client, directory);

        var child = sessions.SessionChildren.Single();

        await IdleUntilTheCloseIsHeldAsync(clock, child);

        var ending = going.EndAsync();

        await WaitUntilAsync(() => rig.Logs.Logged(TeardownWaits), "the client's end never waited for the close");

        var destroying = next.CallAsync(SessionToolSurface.Destroy, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite destroying a session with another one in it while its browser closes",
        });

        await WaitUntilAsync(
            () => File.Exists($"{inner.DataFile}-shm") || child.MethodsReceived.Contains("notifications/cancelled"),
            "the destroy never looked through the folder");

        answer.SetResult();

        await ending.WaitAsync(TestDefaults.InProcessHang);

        var refused = await destroying.WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(TextOf(refused)).IsEqualTo(SessionErrors.SessionsInTheWayOfADestroy(directory, [inner.FullPath]));
        await Assert.That(child.MethodsReceived).DoesNotContain("notifications/cancelled");
        await Assert.That(rig.Logs.Logged(CutShort)).IsFalse();
    }

    /// <summary>
    /// The suite's probe holds the child's <c>browser_close</c> until the test writes a file, so the close is in
    /// flight when the resume arrives. The cookie was written less than 30 s earlier, which is how long Chromium
    /// waits before it saves a cookie by itself, so only a clean close keeps it.
    /// </summary>
    [Test]
    [Property("Ring", "Browser")]
    public async Task AgainstARealBrowserAResumeDuringASlowCloseWaitsAndTheWriteBeforeItSurvives()
    {
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        using var site = LoopbackSite.Start();

        var clock = new ManualClock();
        var period = TimeSpan.FromSeconds(3);
        var release = Path.Combine(await ScratchRoot.PathAsync(), $"close-release-{Guid.NewGuid():N}");

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            opensDefaultSession: false,
            browserIdlePeriod: period,
            clock: clock,
            realSessionChildren: true,
            holdBrowserCloseUntil: release);

        await using var rig = await McpTestHarness.ThroughTheProxyAsync(sessions: sessions);

        var directory = await OpenAsync(rig.Client, sessions, "real-slow-close", ProvisionedBrowsers.Chromium);

        await Assert.That((bool?)(await NavigateToAsync(rig.Client, directory, site.Url("first")))["isError"]).IsNotEqualTo(true);

        var opened = await rig.Client.RoundTripAsync("tools/call", Call("browser_tabs", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite opening a second page in a second tab",
            ["action"] = "new",
            ["url"] = site.Url("second"),
        }));

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));

        // The write, the last call before the session goes idle.
        var written = await rig.Client.RoundTripAsync("tools/call", Call("browser_evaluate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite writing a cookie just before the close",
            ["function"] = $"() => {{ document.cookie = '{CookieName}={CookieValue}; max-age=3600; path=/'; return document.cookie; }}",
        }));

        await Assert.That(TextOf(written)).Contains($"{CookieName}={CookieValue}");

        var sinceTheCookie = Stopwatch.StartNew();
        var child = sessions.RealSessionChildren.Single();
        var timers = clock.TimersCreated;

        // The clock moves one period at a time until the idle close has armed its cap and no further, so that
        // the cap never ends the close.
        await WaitUntilAsync(
            () =>
            {
                if (clock.TimersCreated > timers)
                {
                    return true;
                }

                clock.Advance(period);
                return clock.TimersCreated > timers;
            },
            "the idle close never armed its cap, however far the clock was moved",
            TestDefaults.ProcessHang);

        var resumeId = await rig.Client.BeginAsync("tools/call", Call(SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite resuming while the browser is still closing",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        }));

        var resumed = rig.Client.AwaitAsync(resumeId, SessionToolSurface.Resume);

        await WaitUntilAsync(
            () => resumed.IsCompleted || rig.Logs.Logged(ReopenWaits),
            "the resume neither answered nor said it was waiting for the close",
            TestDefaults.ProcessHang);

        await Assert.That(resumed.IsCompleted).IsFalse()
            .Because("the resume answered while the probe still held the browser's close");
        await Assert.That(child.HoldsMoreThanItsOwnProcesses()).IsTrue()
            .Because("the browser has to be up while its close is held");

        await File.WriteAllTextAsync(release, "the arm lets the close through");
        await SayHowOldTheCookieWasAsync(sinceTheCookie.Elapsed);

        var response = await resumed;

        await Assert.That((bool?)response.Result?["isError"]).IsNotEqualTo(true).Because(TextOf(response.Result));
        await Assert.That(rig.Logs.Logged(UnansweredIdleClose)).IsFalse();
        await Assert.That(sessions.RealSessionChildren.Count).IsEqualTo(2);

        // The reopened browser has both tabs, and the cookie written before the close.
        await BothTabsAreListedAsync(rig.Client, directory, site);

        var read = await rig.Client.RoundTripAsync("tools/call", Call("browser_evaluate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite reading back the cookie written before the close",
            ["function"] = "() => document.cookie",
        }));

        await Assert.That(TextOf(read)).Contains($"{CookieName}={CookieValue}");
    }

    /// <summary>
    /// The same against a session the background kept after its client went, resumed by the client that comes back.
    /// </summary>
    [Test]
    [Property("Ring", "Browser")]
    public async Task AgainstARealBrowserInTheHostAKeptSessionsSlowCloseIsWaitedForByTheNextClient()
    {
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        using var site = LoopbackSite.Start();

        var clock = new ManualClock();
        var period = TimeSpan.FromSeconds(3);
        var release = Path.Combine(await ScratchRoot.PathAsync(), $"close-release-{Guid.NewGuid():N}");

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            opensDefaultSession: false,
            browserIdlePeriod: period,
            clock: clock,
            realSessionChildren: true,
            holdBrowserCloseUntil: release);

        await using var rig = await SessionHostRig.StartAsync(sessions);

        var gone = await rig.ConnectAsync("the client before its restart");
        var directory = await OpenAsync(gone.Client, sessions, "host-real-slow-close", ProvisionedBrowsers.Chromium);

        await Assert.That((bool?)(await NavigateToAsync(gone.Client, directory, site.Url("first")))["isError"]).IsNotEqualTo(true);

        var opened = await gone.CallAsync("browser_tabs", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite opening a second page in a second tab",
            ["action"] = "new",
            ["url"] = site.Url("second"),
        });

        await Assert.That((bool?)opened["isError"]).IsNotEqualTo(true).Because(TextOf(opened));

        var written = await gone.CallAsync("browser_evaluate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite writing a cookie just before its client goes",
            ["function"] = $"() => {{ document.cookie = '{CookieName}={CookieValue}; max-age=3600; path=/'; return document.cookie; }}",
        });

        await Assert.That(TextOf(written)).Contains($"{CookieName}={CookieValue}");

        var sinceTheCookie = Stopwatch.StartNew();

        // The client goes, and the background keeps the session with its browser up.
        await gone.EndAsync();

        await Assert.That(rig.Host.Sessions.Find(directory)).IsNotNull()
            .Because("a session whose client went with its browser up is kept");

        var child = sessions.RealSessionChildren.Single();
        var timers = clock.TimersCreated;

        await WaitUntilAsync(
            () =>
            {
                if (clock.TimersCreated > timers)
                {
                    return true;
                }

                clock.Advance(period);
                return clock.TimersCreated > timers;
            },
            "the kept session's idle close never armed its cap, however far the clock was moved",
            TestDefaults.ProcessHang);

        var next = await rig.ConnectAsync("the same client after its restart");

        var resumeId = await next.Client.BeginAsync("tools/call", Call(SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite's client resuming after its restart, while the browser is closing",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        }));

        var resumed = next.Client.AwaitAsync(resumeId, SessionToolSurface.Resume);

        await WaitUntilAsync(
            () => resumed.IsCompleted || rig.Logs.Logged(ReopenWaits),
            "the resume neither answered nor said it was waiting for the close",
            TestDefaults.ProcessHang);

        await Assert.That(resumed.IsCompleted).IsFalse()
            .Because("the resume answered while the probe still held the kept session's close");
        await Assert.That(child.HoldsMoreThanItsOwnProcesses()).IsTrue()
            .Because("the browser has to be up while its close is held");

        await File.WriteAllTextAsync(release, "the arm lets the close through");
        await SayHowOldTheCookieWasAsync(sinceTheCookie.Elapsed);

        var response = await resumed;
        var text = TextOf(response.Result);

        await Assert.That((bool?)response.Result?["isError"]).IsNotEqualTo(true).Because(text);
        await Assert.That(text).DoesNotContain(SessionAnswers.KeptWhileItsClientWasAway);
        await Assert.That(sessions.RealSessionChildren.Count).IsEqualTo(2);
        await Assert.That(rig.Logs.Logged(UnansweredIdleClose)).IsFalse();

        await BothTabsAreListedAsync(next.Client, directory, site);

        var read = await next.CallAsync("browser_evaluate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite reading back the cookie written before the close",
            ["function"] = "() => document.cookie",
        });

        await Assert.That(TextOf(read)).Contains($"{CookieName}={CookieValue}");
    }

    /// <summary>Waits until the reopened browser lists both tabs it had, and says how long that took.</summary>
    private static async Task BothTabsAreListedAsync(RawPipeClient client, string directory, LoopbackSite site)
    {
        var listings = 0;
        var waited = Stopwatch.StartNew();

        while (true)
        {
            var tabs = TextOf(await CallAsync(client, "browser_tabs", new JsonObject
            {
                ["session"] = directory,
                ["why"] = "the suite reading which tabs the reopened browser restored",
                ["action"] = "list",
            }));
            listings++;

            var took = $"{listings.ToString(CultureInfo.InvariantCulture)} listings and {waited.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)} s";

            if (tabs.Contains(site.Url("first"), StringComparison.Ordinal) && tabs.Contains(site.Url("second"), StringComparison.Ordinal))
            {
                Patience.WaitedFor("both tabs of a reopened browser", waited.Elapsed);
                await OutputLine.SayAsync($"The reopened browser listed both tabs after {took}.");
                return;
            }

            if (waited.Elapsed > TestDefaults.BrowserHang)
            {
                throw new TimeoutException($"the reopened browser never listed both tabs it had, in {took}: {Patience.RanOut("both tabs of a reopened browser", waited.Elapsed, TestDefaults.BrowserHang)}. The last listing was:{Environment.NewLine}{tabs}");
            }

            // Each listing is a row in the session's log and work for the browser, which is still starting.
            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }
    }

    /// <summary>
    /// Says how old the cookie was when the close was let through. Chromium saves a cookie by itself after 30 s, so on a PC
    /// that needed longer the run does not show that the close saved it.
    /// </summary>
    private static Task SayHowOldTheCookieWasAsync(TimeSpan age) => OutputLine.SayAsync(
        $"The cookie was {age.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)} s old when the browser's close was let through"
        + (age < TimeSpan.FromSeconds(30) ? "." : ", so Chromium can have saved it by itself and this run says nothing about the close."));

    /// <summary>Sessions whose close is held until <paramref name="answer"/> completes.</summary>
    private static async Task<RigSessionEnvironment> HostSessionsAsync(Task answer, ManualClock clock) =>
        await RigSessionEnvironment.CreateAsync(
            child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour();
                child.Tools["browser_snapshot"] = new FakeToolBehaviour();
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour { HoldUntil = answer };
            },
            opensDefaultSession: false,
            browserIdlePeriod: ShortPeriod,
            clock: clock);

    /// <summary>
    /// Moves the clock a period at a time until the idle close has armed its cap, and then waits until the double
    /// holds its <c>browser_close</c>. The timers are counted before every move, so that the cap never runs down.
    /// </summary>
    private static async Task IdleUntilTheCloseIsHeldAsync(ManualClock clock, FakePlaywrightChild child)
    {
        var timers = clock.TimersCreated;

        await WaitUntilAsync(
            () =>
            {
                if (clock.TimersCreated > timers || child.HasStopped)
                {
                    return true;
                }

                clock.Advance(ShortPeriod);
                return clock.TimersCreated > timers || child.HasStopped;
            },
            "the idle close neither armed a cap nor ended the child, however far the clock was moved");

        await WaitUntilAsync(
            () => child.ToolCallsReceived.Contains(LiveSession.BrowserCloseTool) || child.HasStopped,
            "the idle close never asked the browser to close");

        await Assert.That(child.ToolCallsReceived).Contains(LiveSession.BrowserCloseTool);
        await Assert.That(child.HasStopped).IsFalse();
    }

    /// <summary>Opens a session and returns its directory.</summary>
    private static async Task<string> OpenAsync(RawPipeClient client, RigSessionEnvironment sessions, string name, string? browser = null)
    {
        var directory = Path.Combine(sessions.Root, name);

        var arguments = new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session the close ordering arms open",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        };

        if (browser is not null)
        {
            arguments["browser"] = browser;
        }

        var answer = await client.RoundTripAsync("tools/call", Call(SessionToolSurface.Init, arguments));

        if ((bool?)answer["isError"] is true)
        {
            throw new InvalidOperationException($"The arm could not open '{directory}': {TextOf(answer)}");
        }

        return directory;
    }

    /// <summary>The arguments of an init or a resume that nothing holds back.</summary>
    private static JsonObject OpeningOf(string tool, string directory) => new()
    {
        ["directory"] = directory,
        [tool is SessionToolSurface.Init ? "purpose" : "why"] = "a session that opens while an update installs",
        ["headed"] = false,
        ["transcript"] = false,
        ["captureNetwork"] = false,
        ["idleMinutes"] = 10,
    };

    private static Task<JsonObject> NavigateToAsync(RawPipeClient client, string directory, string url) =>
        client.RoundTripAsync("tools/call", Call("browser_navigate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite opening a page the reopen has to bring back",
            ["url"] = url,
        }));

    private static JsonObject Call(string tool, JsonObject arguments) =>
        new()
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        };

    /// <summary>The answer to one request among every frame the client has read, or <see langword="null"/>.</summary>
    private static JsonObject? AnswerTo(RawPipeClient client, int id) =>
        client.FramesReceived
            .Where(frame => frame.Length is not 0)
            .Select(frame => JsonNode.Parse(Encoding.UTF8.GetString(frame)) as JsonObject)
            .FirstOrDefault(envelope => envelope?["id"] is { } received && (int?)received == id);

    /// <summary>
    /// What a wait for a double's stop says when it never comes. The double sees its pipes close on a thread of
    /// its own, so <see cref="FakePlaywrightChild.HasStopped"/> can still be false when the call that ended the child
    /// has returned; every test waits for it.
    /// </summary>
    private const string StoppedLate = "the call that ended the session's child returned, and the child never stopped";
}
